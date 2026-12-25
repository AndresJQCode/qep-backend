using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Las rutas de noviembre ante una cotización con plan (spec 2026-12-15 §2, CA-2 y CA-6): no la atienden, no la listan ni la
/// exportan. El modelo de noviembre se retiró (spec 2026-12-24, 756). Una cotización con plan tiene sus precios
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

    private static Task<HttpResponseMessage> CallAsync(
        Setup setup, string route, Guid quotationId, bool writeEvidence = true)
    {
        var url = $"{QuotationsUrl(setup.TenantId)}/{quotationId}";
        var itemId = Guid.CreateVersion7();
        var variantId = Guid.CreateVersion7();
        var save = new SaveQuotationRequest(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), null, null, null, null, null);
        var client = setup.Quotations;

        return route switch
        {
            "get" => ProjectQuotationPlanApiTests.SendAsync(
                client, HttpMethod.Get, url,
                evidence: writeEvidence ? "projects_quotation_november_route_plan_required.json" : null),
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

        using var response = await CallAsync(setup, route, setup.Plan.Id);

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

    // Spec 2026-12-15 §2: con el módulo `projects` apagado manda su guarda, que va antes de la de proyecto.
    [Fact]
    public async Task WithTheModuleOffEveryRouteByIdIsModuleNotEnabled()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await SetUpAsync(factory);
        using var manager = setup.Manager;
        using var quotations = setup.Quotations;
        await DisableModuleAsync(factory, setup.TenantId, TenantModuleKeys.Projects);

        var wrong = new List<string>();
        foreach (var route in Routes.Select(row => row.Data))
        {
            // La evidencia de `get` es la del 422 con el módulo prendido: esta respuesta no la pisa.
            using var response = await CallAsync(setup, route, setup.Plan.Id, writeEvidence: false);
            var text = await response.Content.ReadAsStringAsync(Ct);
            var code = response.StatusCode == HttpStatusCode.Forbidden
                ? JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()
                : null;
            if (code != "tenancy.module_not_enabled")
            {
                wrong.Add($"{route}: {(int)response.StatusCode} {text}");
            }
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public async Task TheNovemberListCustomerHistoryAndExcelLeaveOutPlanQuotations()
    {
        // La cola de exportaciones se reclama de toda la base: préstamo propio.
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        using var manager = setup.Manager;
        using var quotations = setup.Quotations;
        var november = await CreateQuotationAsync(quotations, setup.TenantId, setup.ClientId);
        await MakeNovemberAsync(lease.Factory, november.Id);
        var standard = await CreateQuotationAsync(quotations, setup.TenantId, setup.ClientId);
        var url = QuotationsUrl(setup.TenantId);

        async Task<string[]> ListedAsync(string query, string? evidence = null)
        {
            using var response = await ProjectQuotationPlanApiTests.SendAsync(
                quotations, HttpMethod.Get, $"{url}{query}", evidence: evidence);
            var page = await ReadAsync<QuotationsPageResponse>(response, HttpStatusCode.OK);
            return [.. page.Items.Select(item => item.QuotationNumber)];
        }

        // Spec 2026-12-24 (756): el parámetro `kind` ya no existe y, si llega, se ignora. Siempre salen sólo las estándar: ni la
        // de plan ni la de noviembre, tampoco en el histórico de la ficha del cliente ni en el Excel.
        string[] queries = ["", "?kind=Project", "?kind=All", "?kind=Other"];
        Assert.Equal(
            [standard.QuotationNumber],
            await ListedAsync("", "projects_quotation_november_list_excludes_plan.json"));
        foreach (var query in queries)
        {
            Assert.Equal([standard.QuotationNumber], await ListedAsync(query));
            var separator = query.Length == 0 ? "?" : "&";
            Assert.Equal([standard.QuotationNumber], await ListedAsync($"{query}{separator}clientId={setup.ClientId}"));

            using var export = await quotations.PostAsync(
                $"{url}/export{query}{separator}createdFrom={TodayInBogota().AddDays(-1):yyyy-MM-dd}&createdTo={TodayInBogota():yyyy-MM-dd}",
                content: null,
                Ct);
            var accepted = await ReadAsync<AcceptedDto>(export, HttpStatusCode.Accepted);
            Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(lease.Factory));
            var key = await ExportedFileKeyAsync(lease.Factory, accepted.JobId);
            var sheet = ExportWorkbookReader.Read(await lease.Factory.ObjectStorage.DownloadAsync(key, Ct));
            Assert.Equal([standard.QuotationNumber], sheet.Rows.Skip(1).Select(row => row[0]).ToArray());
        }
    }

    // Spec 2026-12-24 (756), CA-1: una fila del modelo de noviembre no se atiende ni se cambia por ninguna ruta por id con
    // guarda de proyecto. `DELETE /quotations/{id}` no la lleva: un borrador nunca enviado se elimina de forma lógica.
    [Fact]
    public async Task ANovemberRowIsNotServedNorChangedByAnyGuardedRoute()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await SetUpAsync(factory);
        using var manager = setup.Manager;
        using var quotations = setup.Quotations;
        var productId = await CreateProductWithScalesAsync(manager, setup.TenantId);
        var created = await CreateQuotationAsync(quotations, setup.TenantId, setup.ClientId);
        using var added = await quotations.PostAsJsonAsync(
            $"{QuotationsUrl(setup.TenantId)}/{created.Id}/items", new AddQuotationItemRequest(productId, 1m), Ct);
        Assert.True(added.IsSuccessStatusCode, await added.Content.ReadAsStringAsync(Ct));
        await MakeNovemberAsync(factory, created.Id);
        var before = await StoredAsync(factory, created.Id);

        var served = new List<string>();
        foreach (var route in Routes.Select(row => row.Data))
        {
            using var response = await CallAsync(setup, route, created.Id);
            var text = await response.Content.ReadAsStringAsync(Ct);
            var code = response.StatusCode == HttpStatusCode.UnprocessableEntity
                ? JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()
                : null;
            if (code != "quotation.project.plan_required")
            {
                served.Add($"{route}: {(int)response.StatusCode} {code}");
            }
        }

        Assert.Empty(served);
        Assert.Equal(before, await StoredAsync(factory, created.Id));
    }

    // Versión, estado, alcance guardado, líneas y pedidos de una cotización, leídos de la base.
    private static async Task<string> StoredAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.Database
            .SqlQuery<string>(
                $"""
                SELECT concat_ws('|', q.version, q.status, q.project_scope::text,
                    (SELECT string_agg(concat_ws(':', i.variant_id, i.quantity, i.unit_price), ',' ORDER BY i.id)
                     FROM quotations.quotation_items i WHERE i.quotation_id = q.id),
                    (SELECT count(*) FROM quotations.orders o WHERE o.quotation_id = q.id)) AS "Value"
                FROM quotations.quotations q
                WHERE q.id = {quotationId}
                """)
            .SingleAsync(Ct);
    }

    // Spec 2026-12-24 (756), CA-1: ni la creación ni su vista previa aceptan `kind = Project`, con o sin el módulo.
    [Fact]
    public async Task CreatingWithKindProjectIsRejectedInKindAndCreatesNothing()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var quotations = client;
        var clientId = await CreateActiveCustomerAsync(quotations, tenantId);
        var body = $$$"""{"clientId":"{{{clientId}}}","kind":"Project","project":{"pricingMode":"Global","globalPrice":100000}}""";

        async Task AssertRejectedAsync()
        {
            foreach (var url in new[] { QuotationsUrl(tenantId), $"{QuotationsUrl(tenantId)}/preview" })
            {
                using var response = await PostRawAsync(quotations, url, body);
                var text = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode} {text}");
                var problem = JsonDocument.Parse(text).RootElement;
                Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
                Assert.Equal(["kind"], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name.ToLowerInvariant()));
            }
        }

        await AssertRejectedAsync();
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        await AssertRejectedAsync();

        var page = await quotations.GetFromJsonAsync<QuotationsPageResponse>(QuotationsUrl(tenantId), Ct);
        Assert.Empty(page!.Items);
    }

    // El bloque `project` ya no existe en el contrato: si llega, se ignora como cualquier campo desconocido.
    [Fact]
    public async Task AProjectBlockWithoutKindIsIgnored()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var quotations = client;
        var clientId = await CreateActiveCustomerAsync(quotations, tenantId);

        async Task<(int Items, decimal Total)> CreatedAsync(string body)
        {
            using var response = await PostRawAsync(quotations, QuotationsUrl(tenantId), body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
            var created = JsonDocument.Parse(text).RootElement;
            return (created.GetProperty("items").GetArrayLength(), created.GetProperty("total").GetDecimal());
        }

        var with = await CreatedAsync(
            $$$"""{"clientId":"{{{clientId}}}","project":{"pricingMode":"Global","globalPrice":100000,"pricesCurrency":"COP"}}""");
        var without = await CreatedAsync($$$"""{"clientId":"{{{clientId}}}"}""");

        Assert.Equal((0, without.Total), with);
    }

    // Spec 2026-12-24 (756), CA-3: las respuestas de cotización y de pedido ya no dicen de qué tipo es el documento ni traen
    // el alcance ni el modo de precio. El `kind` de cada línea (físico o servicio) es otra cosa y se queda.
    [Fact]
    public async Task StandardResponsesCarryNeitherKindNorProject()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var quotations = client;
        var clientId = await CreateActiveCustomerAsync(quotations, tenantId);
        var product = await CreateProductWithScalesAsync(quotations, tenantId);
        var sent = await CreateSentQuotationAsync(quotations, factory, tenantId, clientId, product);
        using var converted = await quotations.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{sent.Id}/order", new ConvertQuotationToOrderRequest(null, []), Ct);
        var created = await ReadAsync<OrderDetailResponse>(converted, HttpStatusCode.Created);

        async Task<JsonElement> GetAsync(string url)
        {
            using var response = await quotations.GetAsync(url, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {text}");
            return JsonDocument.Parse(text).RootElement;
        }

        var quotationDetail = await GetAsync($"{QuotationsUrl(tenantId)}/{sent.Id}");
        var quotationRow = Assert.Single((await GetAsync(QuotationsUrl(tenantId))).GetProperty("items").EnumerateArray());
        var ordersUrl = $"/api/v1/tenants/{tenantId}/orders";
        var orderDetail = await GetAsync($"{ordersUrl}/{created.Order.Id}");
        var orderRow = Assert.Single((await GetAsync(ordersUrl)).GetProperty("items").EnumerateArray());

        var retired = new List<string>();
        foreach (var (name, element) in new[]
                 {
                     ("quotation", quotationDetail), ("quotation row", quotationRow),
                     ("order", orderDetail.GetProperty("order")), ("order row", orderRow),
                 })
        {
            retired.AddRange(element.EnumerateObject()
                .Where(property => property.Name is "kind" or "project" or "pricingMode")
                .Select(property => $"{name}.{property.Name}"));
        }

        Assert.Empty(retired);
        foreach (var lines in new[] { quotationDetail.GetProperty("items"), orderDetail.GetProperty("items") })
        {
            Assert.Equal("Physical", Assert.Single(lines.EnumerateArray()).GetProperty("kind").GetString());
        }
    }

    private static Task<HttpResponseMessage> PostRawAsync(HttpClient client, string url, string json) =>
        client.PostAsync(url, new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

    // Una fila del modelo de noviembre: ya no se puede crear por la API, así que se siembra por SQL.
    private static async Task MakeNovemberAsync(QepApiFactory factory, Guid quotationId) =>
        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                factory,
                $"""
                UPDATE quotations.quotations
                SET kind = 'Project', project_pricing_mode = 'Global',
                    project_scope = jsonb_build_object(
                        'serviceVariantId', NULL, 'pricingMode', 'Global', 'globalPrice', 100000,
                        'phases', jsonb_build_array(), 'items', jsonb_build_array())
                WHERE id = '{quotationId}'
                """));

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
