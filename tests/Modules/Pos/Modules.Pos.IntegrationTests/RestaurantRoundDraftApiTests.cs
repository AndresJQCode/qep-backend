using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Pos.Api;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Pos.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantScene;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 980, el borrador de comanda con IA de punta a punta, con un doble del analista.</summary>
public sealed class RestaurantRoundDraftApiTests
{
    private const string E5 =
        "Me regalas dos hamburguesas, una sin cebolla, un ajiaco y tres limonadas… no, mejor dos";

    private const string E7 = "Me regalas un sancocho";

    private static readonly string[] Sizes = ["Grande", "Pequeño"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeRestaurantAiAnalyst _analyst = new();

    private QepApiFactory Factory(PostgreSqlContainer database) =>
        new(database.GetConnectionString()) { ConfigureTestServices = _analyst.Register };

    private static Task<HttpResponseMessage> DraftAsync(RestaurantScene scene, HttpClient client, Guid checkId, string? text) =>
        client.PostAsJsonAsync($"{scene.Url}/checks/{checkId}/round-draft", new RoundDraftRequestBody(text), Ct);

    private static async Task<RoundDraftDto> DraftedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        var draft = await response.Content.ReadFromJsonAsync<RoundDraftDto>(Ct);
        Assert.NotNull(draft);
        return draft;
    }

    private static async Task<HttpClient> WaiterAsync(QepApiFactory factory, PostgreSqlContainer database, RestaurantScene scene) =>
        (await InviteMemberAsync(factory, database, scene.Restaurant.Tenant, WaiterPermissions, "cashier")).Client;

    private static Task<Guid> ProductAsync(
        RestaurantScene scene, string code, string name, Guid? categoryId = null,
        IReadOnlyDictionary<string, decimal>? prices = null) =>
        CreateProductAsync(
            scene.Restaurant.Tenant.Seeder, scene.TenantId, code, name, 6_000m, null, prices, categoryId);

    [Fact]
    public async Task TheMenuIsWhatTheWaiterCanOrder()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        var tenant = scene.Restaurant.Tenant;
        var drinks = await CreateCategoryAsync(tenant.Seeder, tenant.TenantId, "Bebidas");
        await CreateShirtLikeProductAsync(tenant, "Jugo", drinks);
        var off = await ProductAsync(scene, "APA-1", "Apagado");
        await ExecuteSqlAsync(database, "UPDATE catalog.products SET is_active = false WHERE id = @id", ("id", off));
        await ProductAsync(
            scene, "EUR-1", "Solo en euros", prices: new Dictionary<string, decimal> { ["EUR"] = 5m });
        var other = await RegisterTenantAsync(factory);
        await CreateProductAsync(other.Seeder, other.TenantId, "OTR-1", "De otro tenant", 1_000m, null);

        await DraftedAsync(await DraftAsync(scene, scene.Manager, scene.CheckId, E5));

        var ask = Assert.Single(_analyst.Asks);
        Assert.Equal(
            """
            {"menu":[{"category":null,"products":{"p1":"Hamburguesa","p2":"Limonada"}},{"category":"Bebidas","products":{"p3":"Jugo – Grande","p4":"Jugo – Pequeño"}}]}
            """,
            ask.InputJson);
    }

    [Fact]
    public async Task TheMenuWarnsOnlyWhenItWasCut()
    {
        await using var database = await StartDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        using var factory = new QepApiFactory(database.GetConnectionString())
        {
            ConfigureTestServices = services => services.AddSingleton<ILoggerProvider>(logs),
        };
        // Dos productos vendibles: Hamburguesa y Limonada.
        var scene = await ArrangeSceneAsync(factory, database);
        using var scope = factory.Services.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IRestaurantMenuReader>();
        bool Warned() => logs.Entries.Any(entry => entry.Contains("reached the read limit", StringComparison.Ordinal));

        Assert.Equal(2, (await reader.ListAsync(scene.TenantId, "COP", 2, Ct)).Count);
        Assert.False(Warned());

        Assert.Equal("Hamburguesa", Assert.Single(await reader.ListAsync(scene.TenantId, "COP", 1, Ct)).Name);
        Assert.True(Warned());
    }

    [Fact]
    public async Task TheE5DictationBecomesADraft()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        var waiter = await WaiterAsync(factory, database, scene);
        await ProductAsync(scene, "AJI-1", "Ajiaco");
        await ProductAsync(scene, "LIM-2", "Limonada de coco");
        _analyst.Respond = ask =>
        {
            var refs = FakeRestaurantAiAnalyst.RefsOf(ask);
            return FakeRestaurantAiAnalyst.Ok($$"""
                {"items":[
                  {"text":"hamburguesa","ref":"{{refs["Hamburguesa"]}}","quantity":1,"note":null},
                  {"text":"hamburguesa","ref":"{{refs["Hamburguesa"]}}","quantity":1,"note":"Sin cebolla"},
                  {"text":"ajiaco","ref":"{{refs["Ajiaco"]}}","quantity":1,"note":null}],
                 "questions":[{"text":"limonadas","refs":["{{refs["Limonada"]}}","{{refs["Limonada de coco"]}}"],"quantity":2,"note":null}],
                 "unmatched":[]}
                """);
        };

        var response = await DraftAsync(scene, waiter, scene.CheckId, E5);

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        var burger = scene.BurgerId;
        var ajiaco = await VariantOfAsync(scene.Restaurant, "Ajiaco");
        var coconut = await VariantOfAsync(scene.Restaurant, "Limonada de coco");
        var expected = $$"""
            {"items":[
              {"variantId":"{{burger}}","productName":"Hamburguesa","quantity":1,"note":null},
              {"variantId":"{{burger}}","productName":"Hamburguesa","quantity":1,"note":"Sin cebolla"},
              {"variantId":"{{ajiaco}}","productName":"Ajiaco","quantity":1,"note":null}],
             "questions":[{"text":"limonadas","quantity":2,"note":null,"options":[
               {"variantId":"{{scene.LemonadeId}}","productName":"Limonada"},
               {"variantId":"{{coconut}}","productName":"Limonada de coco"}]}],
             "unmatched":[]}
            """;
        Assert.True(
            JsonElement.DeepEquals(JsonDocument.Parse(expected).RootElement, JsonDocument.Parse(body).RootElement), body);
        Assert.Equal(E5, Assert.Single(_analyst.Asks).Question);
    }

    [Fact]
    public async Task AProductThatIsNotOnTheMenuComesInUnmatched()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        _analyst.Respond = _ => FakeRestaurantAiAnalyst.Ok(
            """{"items":[],"questions":[],"unmatched":[{"text":"sancocho","quantity":1}]}""");

        var draft = await DraftedAsync(await DraftAsync(scene, scene.Manager, scene.CheckId, E7));

        Assert.Empty(draft.Items);
        Assert.Equal(new RoundDraftUnmatchedDto("sancocho", 1m), Assert.Single(draft.Unmatched));
    }

    [Fact]
    public async Task AVariantOfAnotherTenantNeverComesOut()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        var other = await RestaurantTenant.ArrangeAsync(factory, database);
        await CreateProductAsync(other.Tenant.Seeder, other.Tenant.TenantId, "OTR-1", "Ajeno", 1_000m, null);
        var foreign = await VariantOfAsync(other, "Ajeno");
        var invented = Guid.CreateVersion7();
        _analyst.Respond = _ => FakeRestaurantAiAnalyst.Ok($$"""
            {"items":[{"text":"ajeno","ref":"{{foreign}}","quantity":1,"note":null}],
             "questions":[{"text":"inventado","refs":["{{invented}}","{{foreign}}"],"quantity":1,"note":null}],
             "unmatched":[]}
            """);

        var response = await DraftAsync(scene, scene.Manager, scene.CheckId, E5);

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        Assert.DoesNotContain(foreign.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(invented.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(foreign.ToString(), Assert.Single(_analyst.Asks).InputJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ADraftTouchesNeitherTheCheckNorTheKitchen()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        _analyst.Respond = ask => FakeRestaurantAiAnalyst.Ok($$"""
            {"items":[{"text":"hamburguesa","ref":"{{FakeRestaurantAiAnalyst.RefsOf(ask)["Hamburguesa"]}}","quantity":1,"note":null}],
             "questions":[],"unmatched":[]}
            """);
        var before = await scene.Manager.GetStringAsync($"{scene.Url}/checks/{scene.CheckId}", Ct);

        Assert.Single((await DraftedAsync(await DraftAsync(scene, scene.Manager, scene.CheckId, E5))).Items);

        Assert.Equal(before, await scene.Manager.GetStringAsync($"{scene.Url}/checks/{scene.CheckId}", Ct));
        Assert.Equal(0, await RoundsOfAsync(database, scene.TenantId));
        var kitchen = await scene.Manager.GetFromJsonAsync<KitchenBoardDto>($"{scene.Url}/kitchen", Ct);
        Assert.Empty(kitchen!.Rounds);
        Assert.Equal(1, await CountAsync(
            database,
            "SELECT count(*) FROM pos.round_draft_requests WHERE tenant_id = @tenantId AND status = 'Ok' "
            + "AND input_tokens = 120 AND output_tokens = 45 AND completed_at IS NOT NULL",
            ("tenantId", scene.TenantId)));
        Assert.Equal(1, await AuditCountAsync(database, scene.TenantId, "restaurant.round.drafted"));
    }

    [Fact]
    public async Task WhatTheDraftProposesIsAcceptedByRounds()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        _analyst.Respond = ask =>
        {
            var refs = FakeRestaurantAiAnalyst.RefsOf(ask);
            return FakeRestaurantAiAnalyst.Ok($$"""
                {"items":[
                  {"text":"hamburguesa","ref":"{{refs["Hamburguesa"]}}","quantity":1.5,"note":"{{new string('a', 250)}}"},
                  {"text":"limonada","ref":"{{refs["Limonada"]}}","quantity":2,"note":null}],
                 "questions":[],"unmatched":[]}
                """);
        };
        var draft = await DraftedAsync(await DraftAsync(scene, scene.Manager, scene.CheckId, E5));

        var sent = await SendAsync(
            scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(),
            [.. draft.Items.Select(item => Item(item.VariantId, item.Quantity, item.Note))]);

        await DetailAsync(sent, HttpStatusCode.Created);
    }

    [Fact]
    public async Task EachErrorHasItsStatusAndCode()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        var tenant = scene.Restaurant.Tenant;
        var reader = await InviteMemberAsync(factory, database, tenant, [RestaurantPermissions.TableRead], "cashier");
        Task<HttpResponseMessage> Draft(string? text = E5) => DraftAsync(scene, scene.Manager, scene.CheckId, text);

        // La política responde un 403 sin cuerpo; el código authorization.denied lo pone el handler y lo prueban las unitarias.
        Assert.Equal(HttpStatusCode.Forbidden, (await DraftAsync(scene, reader.Client, scene.CheckId, E5)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Client.GetAsync($"{scene.Url}/ai-status", Ct)).StatusCode);

        var invalid = await ProblemAsync(await Draft("   "), HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(invalid.GetProperty("errors").TryGetProperty("text", out _));

        await ProblemAsync(
            await DraftAsync(scene, scene.Manager, Guid.CreateVersion7(), E5),
            HttpStatusCode.NotFound, "restaurant.check.not_found");

        _analyst.Availability = new RestaurantAiAvailability(false, "no_provider_key");
        await ProblemAsync(await Draft(), HttpStatusCode.UnprocessableEntity, "restaurant.ai.unavailable");
        _analyst.Availability = new RestaurantAiAvailability(true, null);
        Assert.Empty(_analyst.Asks);

        _analyst.Respond = _ => FakeRestaurantAiAnalyst.Failure(RestaurantAiOutcome.RateLimited, TimeSpan.FromSeconds(12));
        var limited = await ProblemAsync(await Draft(), HttpStatusCode.TooManyRequests, "restaurant.ai.rate_limited");
        Assert.Equal(12, limited.GetProperty("retryAfterSeconds").GetInt32());

        _analyst.Respond = _ => FakeRestaurantAiAnalyst.Failure(RestaurantAiOutcome.ProviderFailed);
        await ProblemAsync(await Draft(), HttpStatusCode.BadGateway, "restaurant.ai.provider_failed");

        _analyst.Respond = _ => FakeRestaurantAiAnalyst.Ok("""{"items":[]}""");
        await ProblemAsync(await Draft(), HttpStatusCode.BadGateway, "restaurant.ai.invalid_answer");

        Assert.Equal(HttpStatusCode.OK, (await ReleaseAsync(scene)).StatusCode);
        await ProblemAsync(await Draft(), HttpStatusCode.UnprocessableEntity, "restaurant.check.closed");
    }

    [Fact]
    public async Task WithTheRestaurantOffEverythingIsForbiddenAndWithTheAiOffTheStatusSaysWhy()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        _analyst.Availability = new RestaurantAiAvailability(false, "module_off");

        var status = await scene.Manager.GetFromJsonAsync<RestaurantAiStatusDto>($"{scene.Url}/ai-status", Ct);

        Assert.Equal(new RestaurantAiStatusDto(false, "module_off"), status);
        await ProblemAsync(
            await DraftAsync(scene, scene.Manager, scene.CheckId, E5),
            HttpStatusCode.UnprocessableEntity, "restaurant.ai.unavailable");

        await DisableModuleAsync(database, scene.TenantId, "restaurant");

        // Como el resto del restaurante: los permisos dejan de concederse y la política responde 403 sin cuerpo.
        Assert.Equal(HttpStatusCode.Forbidden, (await scene.Manager.GetAsync($"{scene.Url}/ai-status", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DraftAsync(scene, scene.Manager, scene.CheckId, E5)).StatusCode);
        Assert.Empty(_analyst.Asks);
    }

    [Fact]
    public async Task TwoAtOnceOnTheLastSlotLeaveOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Factory(database);
        var scene = await ArrangeSceneAsync(factory, database);
        var waiter = await InviteMemberAsync(factory, database, scene.Restaurant.Tenant, WaiterPermissions, "cashier");
        var member = new MemberId(waiter.MembershipId);
        using (var seed = factory.Services.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<PosDbContext>();
            for (var attempt = 0; attempt < 119; attempt++)
            {
                db.RoundDraftRequests.Add(RoundDraftRequest.Start(
                    Guid.CreateVersion7(), scene.TenantId, scene.CheckId, member, DateTimeOffset.UtcNow.AddMinutes(-10)));
            }

            await db.SaveChangesAsync(Ct);
        }

        // Con el candado del miembro retenido, las dos hacen fila: la segunda cuenta la primera.
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldAsync(
            holder, "SELECT pg_advisory_xact_lock(20261140, hashtext(@key))",
            ("key", $"{scene.TenantId}:{waiter.MembershipId}"));
        var first = DraftAsync(scene, waiter.Client, scene.CheckId, E5);
        var second = DraftAsync(scene, waiter.Client, scene.CheckId, E5);
        await WaitUntilAsync(
            async () => await WaitingOnAsync(database, "pg_advisory_xact_lock") == 2,
            "two drafts to be waiting on the member lock", first, second);
        await held.RollbackAsync(Ct);

        var statuses = new[] { (await first).StatusCode, (await second).StatusCode };
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses.Order());
        Assert.Single(_analyst.Asks);
    }

    /// <summary>Un producto con la opción «Tamaño» en dos valores, en una categoría.</summary>
    private static async Task CreateShirtLikeProductAsync(PosTenant tenant, string name, Guid categoryId)
    {
        var catalog = $"/api/v1/tenants/{tenant.TenantId}/catalog";
        var optionResponse = await tenant.Seeder.PostAsJsonAsync(
            $"{catalog}/options", new { name = "Tamaño", values = Sizes }, Ct);
        optionResponse.EnsureSuccessStatusCode();
        var option = await optionResponse.Content.ReadFromJsonAsync<OptionDto>(Ct);
        var productResponse = await tenant.Seeder.PostAsJsonAsync(
            $"{catalog}/products",
            new
            {
                name,
                categoryId,
                optionIds = new[] { option!.Id },
                variants = option.Values.Select(value => new
                {
                    code = $"{name}-{value.Name}",
                    optionValueIds = new[] { value.Id },
                    pricing = new
                    {
                        prices = new Dictionary<string, decimal> { ["COP"] = 4_000m },
                        scales = new object[]
                        {
                            new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 },
                        },
                        packagingUnits = Array.Empty<int>(),
                    },
                }).ToArray(),
            },
            Ct);
        Assert.True(productResponse.IsSuccessStatusCode, await productResponse.Content.ReadAsStringAsync(Ct));
    }

    private sealed record OptionValueDto(Guid Id, string Name);

    private sealed record OptionDto(Guid Id, IReadOnlyList<OptionValueDto> Values);
}
