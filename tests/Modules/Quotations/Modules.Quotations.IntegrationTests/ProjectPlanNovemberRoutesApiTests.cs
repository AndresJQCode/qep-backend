using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Las rutas de noviembre ante una cotización con plan (spec 2026-12-15 §2, CA-2 y CA-6): no la atienden, no la listan ni la
/// exportan, y una cotización de proyecto de noviembre sigue guardándose y convirtiéndose. Una cotización con plan tiene sus precios
/// en otra forma y sólo los ve quien gestiona proyectos: por una ruta de noviembre no sale ninguno.
/// </summary>
public sealed class ProjectPlanNovemberRoutesApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] PricingWords = ["rate", "price", "suggested", "total", "value"];

    private sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        HttpClient Quotations,
        Guid TenantId,
        Guid ClientId,
        ProjectQuotationDto Plan);

    // Un tenant con `projects` prendido, una cotización con plan con el alcance y los precios sembrados, y dos clientes del mismo
    // dueño: uno con permisos de proyectos y otro con sólo los de cotizaciones y pedidos (el que usa las rutas de noviembre).
    private static async Task<Setup> SetUpAsync(QepApiFactory factory)
    {
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, _) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var (development, _) = await SaveProjectRolesAsync(manager, tenantId);
        var plan = await ProjectQuotationPlanApiTests.CreateAsync(
            manager,
            tenantId,
            new
            {
                clientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal para agendar citas.",
                leadMemberId = leadId,
                estimatorMemberId = estimatorId,
                promisedOn = "2027-02-01",
            });
        await SeedProjectPlanAsync(
            factory,
            plan.Id,
            new ProjectPlan(
                plan.Name,
                plan.ClientRequest,
                estimatorId,
                plan.PromisedOn,
                ProjectQuotationStage.Estimating,
                ProjectPlanScope.Create(
                    [
                        new ProjectPlanPhase(
                            Guid.CreateVersion7(), "Descubrimiento", false,
                            [
                                new ProjectPlanItem(
                                    Guid.CreateVersion7(), "Talleres", null,
                                    [new ProjectPlanEstimate(development, 8m)], Guid.CreateVersion7(), 2_000_000m),
                            ],
                            5_000_000m),
                    ],
                    [],
                    string.Empty,
                    string.Empty)));
        var quotations = CreateClient(
            factory, ownerUserId.ToString(), tenantId.ToString(), ManagerPermissions);
        return new Setup(factory, manager, quotations, tenantId, clientId, plan);
    }

    public static TheoryData<string> Routes => new()
    {
        "get", "history", "save", "preview", "change-client", "add-item", "batch-items", "update-item", "remove-item",
        "send", "mark-sent", "pdf", "void", "convert", "convert-preview",
    };

    private static Task<HttpResponseMessage> CallAsync(Setup setup, string route)
    {
        var url = $"{QuotationsUrl(setup.TenantId)}/{setup.Plan.Id}";
        var itemId = Guid.CreateVersion7();
        var variantId = Guid.CreateVersion7();
        var save = new SaveQuotationRequest(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), null, null, null, null, null);
        var client = setup.Quotations;

        return route switch
        {
            "get" => ProjectQuotationPlanApiTests.SendAsync(
                client, HttpMethod.Get, url, evidence: "projects_quotation_november_route_plan_required.json"),
            "history" => client.GetAsync($"{url}/history", Ct),
            "save" => ProjectQuotationPlanApiTests.SendAsync(client, HttpMethod.Put, url, save, ifMatch: "1"),
            "preview" => client.PostAsJsonAsync($"{url}/preview", save, Ct),
            "change-client" => client.PutAsJsonAsync($"{url}/client", new ChangeQuotationClientRequest(setup.ClientId), Ct),
            "add-item" => client.PostAsJsonAsync($"{url}/items", new AddQuotationItemRequest(variantId, 1m), Ct),
            "batch-items" => client.PostAsJsonAsync(
                $"{url}/items/batch", new BatchUpdateQuotationItemsRequest([new(variantId, 1m)], []), Ct),
            "update-item" => client.PutAsJsonAsync($"{url}/items/{itemId}", new UpdateQuotationItemRequest(2m), Ct),
            "remove-item" => client.DeleteAsync($"{url}/items/{itemId}", Ct),
            "send" => client.PostAsync($"{url}/send", content: null, Ct),
            "mark-sent" => client.PostAsync($"{url}/mark-sent", content: null, Ct),
            "pdf" => client.PostAsync($"{url}/pdf", content: null, Ct),
            "void" => client.PostAsync($"{url}/void", content: null, Ct),
            "convert" => client.PostAsJsonAsync($"{url}/order", new ConvertQuotationToOrderRequest(null, []), Ct),
            "convert-preview" => client.GetAsync($"{url}/order/preview", Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown route."),
        };
    }

    private static IEnumerable<string> PropertyNamesDeep(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .SelectMany(property => PropertyNamesDeep(property.Value).Prepend(property.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(PropertyNamesDeep),
        _ => [],
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task EveryNovemberRouteByIdAnswersPlanRequired(string route)
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await SetUpAsync(factory);
        using var manager = setup.Manager;
        using var quotations = setup.Quotations;

        using var response = await CallAsync(setup, route);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{route}: {(int)response.StatusCode} {text}");
        var problem = JsonDocument.Parse(text).RootElement;
        Assert.Equal("quotation.project.plan_required", problem.GetProperty("code").GetString());
        // CA-2: ni el cuerpo de este error ni nada de la cotización con plan sale por una ruta de noviembre, y lo sembrado (precios
        // de fase y de ítem) no aparece con ningún nombre.
        Assert.DoesNotContain(
            PropertyNamesDeep(problem),
            name => PricingWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        foreach (var seeded in new[] { "5000000", "2000000", "120000" })
        {
            Assert.DoesNotContain(seeded, text, StringComparison.Ordinal);
        }

        // Ninguna ruta de noviembre la tocó: sigue en su versión y su estado.
        using var after = await ProjectQuotationPlanApiTests.SendAsync(
            manager, HttpMethod.Get, $"{ProjectsUrl(setup.TenantId)}/quotations/{setup.Plan.Id}");
        var detail = JsonDocument.Parse(await after.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal((setup.Plan.Version, "Draft", "Estimating"),
            (detail.GetProperty("version").GetInt64(), detail.GetProperty("status").GetString(), detail.GetProperty("stage").GetString()));
    }

    [Fact]
    public async Task TheNovemberListCustomerHistoryAndExcelLeaveOutPlanQuotations()
    {
        // La cola de exportaciones se reclama de toda la base: préstamo propio.
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        using var manager = setup.Manager;
        using var quotations = setup.Quotations;
        var november = await ReadAsync<QuotationResponse>(
            await quotations.PostAsJsonAsync(
                QuotationsUrl(setup.TenantId),
                new CreateQuotationRequest(setup.ClientId, null, null, null, null, null, Kind: "Project"),
                Ct),
            HttpStatusCode.Created);
        var standard = await CreateQuotationAsync(quotations, setup.TenantId, setup.ClientId);
        var url = QuotationsUrl(setup.TenantId);

        async Task<string[]> ListedAsync(string query, string? evidence = null)
        {
            using var response = await ProjectQuotationPlanApiTests.SendAsync(
                quotations, HttpMethod.Get, $"{url}{query}", evidence: evidence);
            var page = await ReadAsync<QuotationsPageResponse>(response, HttpStatusCode.OK);
            return [.. page.Items.Select(item => item.QuotationNumber)];
        }

        var all = await ListedAsync("?kind=All", "projects_quotation_november_list_excludes_plan.json");
        Assert.Equivalent(new[] { november.QuotationNumber, standard.QuotationNumber }, all);
        Assert.Equal([november.QuotationNumber], await ListedAsync("?kind=Project"));
        // El histórico de la ficha del cliente trae todo lo del cliente, sin la que tiene plan.
        Assert.Equivalent(
            new[] { november.QuotationNumber, standard.QuotationNumber },
            await ListedAsync($"?kind=All&clientId={setup.ClientId}"));
        Assert.DoesNotContain(setup.Plan.QuotationNumber, await ListedAsync($"?kind=All&quotationNumber={setup.Plan.QuotationNumber}"));

        using var export = await quotations.PostAsync(
            $"{url}/export?kind=All&createdFrom={TodayInBogota().AddDays(-1):yyyy-MM-dd}&createdTo={TodayInBogota():yyyy-MM-dd}",
            content: null,
            Ct);
        var accepted = await ReadAsync<AcceptedDto>(export, HttpStatusCode.Accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(lease.Factory));
        var key = await ExportedFileKeyAsync(lease.Factory, accepted.JobId);
        var sheet = ExportWorkbookReader.Read(await lease.Factory.ObjectStorage.DownloadAsync(key, Ct));
        var exported = sheet.Rows.Skip(1).Select(row => row[0]).ToArray();
        Assert.Equivalent(new[] { november.QuotationNumber, standard.QuotationNumber }, exported);
        Assert.DoesNotContain(setup.Plan.QuotationNumber, exported);
    }

    // CA-6: una cotización de proyecto de noviembre se sigue editando (servicio y precio por fase) y convirtiendo en pedido, con su
    // línea al total.
    [Fact]
    public async Task ANovemberProjectQuotationStillSavesAndConverts()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await SetUpAsync(factory);
        using var manager = setup.Manager;
        using var quotations = setup.Quotations;
        var serviceId = await ProjectQuotationsApiTests.CreateServiceAsync(manager, setup.TenantId);
        var firstPhase = Guid.CreateVersion7();
        var secondPhase = Guid.CreateVersion7();
        var account = await CreateCompanyWithBankAccountAsync(manager, setup.TenantId);
        var billing = new QuotationBillingAccountRequest(
            account.CompanyId, account.BankName, account.AccountNumber, account.Currency);
        ProjectScopeRequest Scope(decimal first, decimal second) =>
            new(
                serviceId,
                "PerPhase",
                null,
                [
                    new ProjectPhaseRequest(
                        firstPhase, "Descubrimiento", first, [new ProjectItemRequest(Guid.CreateVersion7(), "Talleres")]),
                    new ProjectPhaseRequest(secondPhase, "Entrega", second, null),
                ],
                null,
                "COP");
        var created = await ReadAsync<QuotationResponse>(
            await quotations.PostAsJsonAsync(
                QuotationsUrl(setup.TenantId),
                new CreateQuotationRequest(
                    setup.ClientId, null, null, null, null, billing, Kind: "Project", Project: Scope(100_000m, 50_000m)),
                Ct),
            HttpStatusCode.Created);

        using var saveRequest = new HttpRequestMessage(HttpMethod.Put, $"{QuotationsUrl(setup.TenantId)}/{created.Id}")
        {
            Content = JsonContent.Create(
                new SaveQuotationRequest(
                    TodayInBogota().AddDays(30), null, null, null, billing, null, Project: Scope(600_000m, 400_000m))),
        };
        saveRequest.Headers.IfMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue($"\"{created.Version}\""));
        using var saved = await quotations.SendAsync(saveRequest, Ct);
        var edited = await ReadAsync<QuotationResponse>(saved, HttpStatusCode.OK);
        Assert.Equal(1_000_000m, edited.Project!.Total);
        var sent = await ReadAsync<QuotationResponse>(
            await quotations.PostAsync($"{QuotationsUrl(setup.TenantId)}/{created.Id}/mark-sent", content: null, Ct),
            HttpStatusCode.OK);
        Assert.Equal("Sent", sent.Status);

        using var convertRequest = new HttpRequestMessage(HttpMethod.Post, $"{QuotationsUrl(setup.TenantId)}/{created.Id}/order")
        {
            Content = JsonContent.Create(new ConvertQuotationToOrderRequest(null, [])),
        };
        using var converted = await quotations.SendAsync(convertRequest, Ct);
        await ApiEvidence.WriteAsync(
            "projects_quotation_november_project_still_converts.json", convertRequest, new ConvertQuotationToOrderRequest(null, []), converted);

        Assert.True(converted.IsSuccessStatusCode, await converted.Content.ReadAsStringAsync(Ct));
        var order = await converted.Content.ReadConvertedOrderAsync(Ct);
        Assert.NotNull(order);
        Assert.Equal("Project", order.Kind);
        Assert.Equal(1_000_000m, order.Project!.Total);
        var detail = await quotations.GetFromJsonAsync<OrderDetailResponse>(
            $"/api/v1/tenants/{setup.TenantId}/orders/{order.Id}", Ct);
        var line = Assert.Single(detail!.Items);
        Assert.Equal((serviceId, 1m, 1_000_000m), (line.VariantId, line.Quantity, line.UnitPrice));
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        var value = JsonSerializer.Deserialize<T>(text, JsonSerializerOptions.Web);
        Assert.NotNull(value);
        return value;
    }

    private sealed record AcceptedDto(Guid JobId, DateTimeOffset RequestedAt);
}
