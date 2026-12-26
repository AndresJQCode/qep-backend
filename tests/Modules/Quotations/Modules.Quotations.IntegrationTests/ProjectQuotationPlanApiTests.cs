using System.Net;
using System.Net.Http.Headers;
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
/// La cotización de proyecto con plan por HTTP (spec 2026-12-15 §2), contra Postgres real: crear, leer, editar la cabecera, la lista
/// y que sin <c>projects.manage</c> ninguna ruta devuelva precio (CA-2). Cada prueba prende <c>projects</c> en su propio tenant, así
/// que el host compartido sigue sirviendo. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectQuotationPlanApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string AuditEvent = "platform.audit.recorded.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        Guid TenantId,
        Guid LeadId,
        Guid ClientId,
        Guid EstimatorId,
        Guid EstimatorUserId,
        Guid Development,
        Guid Design);

    // Un tenant con el módulo prendido, un cliente activo, roles guardados («Desarrollo» y «Diseño»), el dueño como líder y un
    // estimador sembrado.
    private async Task<Setup> SetUpAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, estimatorUserId) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var (development, design) = await SaveProjectRolesAsync(manager, tenantId);
        return new Setup(factory, manager, tenantId, leadId, clientId, estimatorId, estimatorUserId, development, design);
    }

    private static string QuotationsOf(Guid tenantId) => $"{ProjectsUrl(tenantId)}/quotations";

    private static object CreateBody(Setup setup, Guid? estimatorId = null, Guid? leadId = null) =>
        new
        {
            clientId = setup.ClientId,
            name = "Portal de pacientes",
            clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
            leadMemberId = leadId ?? setup.LeadId,
            estimatorMemberId = estimatorId ?? setup.EstimatorId,
            promisedOn = "2027-02-01",
        };

    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, object? body = null, string? evidence = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (ifMatch is not null)
        {
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{ifMatch}\""));
        }

        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static async Task<ProjectQuotationDto> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        var dto = JsonSerializer.Deserialize<ProjectQuotationDto>(text, JsonSerializerOptions.Web);
        Assert.NotNull(dto);
        return dto;
    }

    // Los DTO son records con listas: se comparan por su JSON, que es lo que viaja.
    internal static string Json(ProjectQuotationDto dto) => JsonSerializer.Serialize(dto, JsonSerializerOptions.Web);

    internal static async Task<ProjectQuotationDto> CreateAsync(HttpClient manager, Guid tenantId, object body)
    {
        using var response = await SendAsync(manager, HttpMethod.Post, QuotationsOf(tenantId), body);
        return await ReadAsync(response, HttpStatusCode.Created);
    }

    internal static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode expected, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        var root = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(code, root.GetProperty("code").GetString());
        return root;
    }

    private static async Task<IReadOnlyList<string>> HistoryOfAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.QuotationHistoryEntries
            .AsNoTracking()
            .Where(entry => entry.QuotationId == new QuotationId(quotationId))
            .OrderBy(entry => entry.EventAt)
            .Select(entry => entry.EventType.ToString())
            .ToListAsync(Ct);
    }

    private static async Task<IReadOnlyList<string>> AuditActionsOfAsync(QepApiFactory factory, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, AuditEvent))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("action").GetString()!)];

    [Fact]
    public async Task CreatingAProjectQuotationOpensItInEstimating()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Post, QuotationsOf(setup.TenantId), CreateBody(setup), "projects_quotation_created.json");

        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        Assert.EndsWith($"/projects/quotations/{created.Id}", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.Equal(("Estimating", "Draft", 1L), (created.Stage, created.Status, created.Version));
        Assert.Equal("Portal de pacientes", created.Name);
        Assert.Equal((setup.ClientId, "Verde Esencial S.A.S."), (created.ClientId, created.ClientName));
        Assert.Equal(setup.LeadId, created.LeadMemberId);
        Assert.Equal((setup.EstimatorId, "Estela Estimadora"), (created.EstimatorMemberId, created.EstimatorName));
        Assert.Equal(new DateOnly(2027, 2, 1), created.PromisedOn);
        Assert.Empty(created.Scope.Phases);
        Assert.Empty(created.Scope.Items);
        Assert.Equal((0, 0, 0m, 0), (created.Progress.Phases, created.Progress.Items, created.Progress.Hours, created.Progress.ItemsWithoutEstimate));
        Assert.Empty(created.Progress.HoursByRole);
        Assert.Equal([new ProjectPlanGapDto("ScopeEmpty", null, 1)], created.Missing);
        Assert.NotNull(created.Pricing);
        Assert.Equal(["Update", "EditScope", "SubmitScope", "Void", "Comment", "Duplicate"], created.AllowedActions);
        Assert.StartsWith("QUO-", created.QuotationNumber, StringComparison.Ordinal);

        Assert.Equal(["Created"], await HistoryOfAsync(setup.Factory, created.Id));
        Assert.Contains("quotation.project.created", await AuditActionsOfAsync(setup.Factory, created.Id));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{created.Id}");
        Assert.Equal(Json(created), Json(await ReadAsync(fetched, HttpStatusCode.OK)));
    }

    [Fact]
    public async Task AnEstimatorWhoIsNotAnActiveMemberIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var (suspendedId, _) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Sergio Suspendido", state: "Suspended");

        using var response = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            QuotationsOf(setup.TenantId),
            CreateBody(setup, estimatorId: suspendedId),
            "projects_quotation_member_invalid.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
        Assert.Equal(["estimatorMemberId"], problem.GetProperty("errors").EnumerateObject().Select(field => field.Name));
    }

    [Fact]
    public async Task ALeadOrEstimatorOutsideProjectMembersIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        // Activo, pero con el rol advisor: sin projects.work ni projects.manage no es miembro elegible de Proyectos.
        var (advisorId, _) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Ada Asesora");

        using var asEstimator = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            QuotationsOf(setup.TenantId),
            CreateBody(setup, estimatorId: advisorId),
            "projects_quotation_member_not_eligible.json");
        using var asLead = await SendAsync(
            setup.Manager, HttpMethod.Post, QuotationsOf(setup.TenantId), CreateBody(setup, leadId: advisorId));

        var estimatorProblem = await ProblemAsync(asEstimator, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
        Assert.Equal(["estimatorMemberId"], estimatorProblem.GetProperty("errors").EnumerateObject().Select(field => field.Name));
        var leadProblem = await ProblemAsync(asLead, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
        Assert.Equal(["leadMemberId"], leadProblem.GetProperty("errors").EnumerateObject().Select(field => field.Name));

        var (workerId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Walter Trabajador");
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup, estimatorId: workerId));
        using var updated = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{created.Id}",
            new
            {
                name = "Portal de pacientes",
                clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                leadMemberId = advisorId,
                estimatorMemberId = workerId,
                promisedOn = "2027-02-01",
            },
            ifMatch: created.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var updateProblem = await ProblemAsync(updated, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
        Assert.Equal(["leadMemberId"], updateProblem.GetProperty("errors").EnumerateObject().Select(field => field.Name));
        using var after = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{created.Id}");
        Assert.Equal(created.Version, (await ReadAsync(after, HttpStatusCode.OK)).Version);
    }

    // Una cotización ya guardada cuyo líder o estimador dejó de ser elegible (se le quitó el permiso al rol, o lo asignó Soporte)
    // sigue siendo editable mientras la edición no toque esos campos: sólo se valida el id que cambia.
    [Fact]
    public async Task SavingWithTheSameLeadAndEstimatorStillWorksWhenTheyStoppedBeingEligible()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var (leadId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Lina Líder");
        var (estimatorId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Walter Trabajador");
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup, estimatorId: estimatorId, leadId: leadId));
        await ExecuteSqlAsync(
            setup.Factory,
            $"UPDATE tenancy.memberships SET roles = ARRAY['advisor']::text[] WHERE id IN ('{leadId}', '{estimatorId}')");

        using var updated = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{created.Id}",
            new
            {
                name = "Portal de pacientes v2",
                clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                leadMemberId = leadId,
                estimatorMemberId = estimatorId,
                promisedOn = "2027-02-01",
            },
            ifMatch: created.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var detail = await ReadAsync(updated, HttpStatusCode.OK);
        Assert.Equal((leadId, "Portal de pacientes v2"), (detail.LeadMemberId, detail.Name));
        Assert.Equal(created.Version + 1, detail.Version);
    }

    [Fact]
    public async Task ChangingTheEstimatorToANonEligibleMemberIs422EvenIfTheCurrentOneIsNotEligible()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var (estimatorId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Walter Trabajador");
        var (advisorId, _) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Ada Asesora");
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup, estimatorId: estimatorId));
        await ExecuteSqlAsync(
            setup.Factory, $"UPDATE tenancy.memberships SET roles = ARRAY['advisor']::text[] WHERE id = '{estimatorId}'");

        using var updated = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{created.Id}",
            new
            {
                name = "Portal de pacientes",
                clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                leadMemberId = setup.LeadId,
                estimatorMemberId = advisorId,
                promisedOn = "2027-02-01",
            },
            ifMatch: created.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var problem = await ProblemAsync(updated, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
        Assert.Equal(["estimatorMemberId"], problem.GetProperty("errors").EnumerateObject().Select(field => field.Name));
    }

    [Fact]
    public async Task AMemberWithProjectsWorkCanLeadAndEstimate()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var (leadId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Lina Líder");
        var (estimatorId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Walter Trabajador");

        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup, estimatorId: estimatorId, leadId: leadId));

        Assert.Equal(leadId, created.LeadMemberId);
        using var members = await SendAsync(setup.Manager, HttpMethod.Get, $"{ProjectsUrl(setup.TenantId)}/members");
        var text = await members.Content.ReadAsStringAsync(Ct);
        Assert.True(members.IsSuccessStatusCode, text);
        var listed = JsonDocument.Parse(text).RootElement.EnumerateArray().Select(row => row.GetProperty("memberId").GetGuid()).ToList();
        Assert.Contains(leadId, listed);
        Assert.Contains(estimatorId, listed);
    }

    [Fact]
    public async Task UpdatingTheHeaderNeedsTheCurrentVersion()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup));
        var (otherLeadId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Lina Líder");
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var update = new
        {
            name = "Portal de pacientes v2",
            clientRequest = "Un portal con citas y recordatorios.",
            leadMemberId = otherLeadId,
            estimatorMemberId = setup.EstimatorId,
            promisedOn = "2027-03-01",
        };

        using var updated = await SendAsync(
            setup.Manager, HttpMethod.Put, url, update, "projects_quotation_updated.json", ifMatch: "1");
        using var withoutIfMatch = await SendAsync(setup.Manager, HttpMethod.Put, url, update);
        using var stale = await SendAsync(
            setup.Manager, HttpMethod.Put, url, update, "projects_quotation_stale_version.json", ifMatch: "1");

        var detail = await ReadAsync(updated, HttpStatusCode.OK);
        Assert.Equal("\"2\"", updated.Headers.ETag?.Tag);
        Assert.Equal((otherLeadId, 2L), (detail.LeadMemberId, detail.Version));
        Assert.Equal(("Portal de pacientes v2", new DateOnly(2027, 3, 1)), (detail.Name, detail.PromisedOn));
        await ProblemAsync(withoutIfMatch, HttpStatusCode.PreconditionRequired, "precondition.if_match_required");
        await ProblemAsync(stale, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        // Lo guardado es lo que se leyó: la edición dejó su fila de historial y su auditoría, y la versión vieja no pisó nada.
        Assert.Equal(["Created", "Edited"], await HistoryOfAsync(setup.Factory, created.Id));
        Assert.Contains("quotation.project.updated", await AuditActionsOfAsync(setup.Factory, created.Id));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        Assert.Equal(Json(detail), Json(await ReadAsync(fetched, HttpStatusCode.OK)));
    }

    [Fact]
    public async Task AnotherTenantIs403AndTheModuleOffIs403ModuleNotEnabled()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup));
        var standard = await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);

        using var otherTenant = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{QuotationsOf(Guid.CreateVersion7())}/{created.Id}");
        using var notAPlan = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{standard.Id}");
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Projects);
        using var moduleOff = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{created.Id}");

        await ProblemAsync(otherTenant, HttpStatusCode.Forbidden, "authorization.denied");
        await ProblemAsync(notAPlan, HttpStatusCode.NotFound, "quotation.quotation.not_found");
        await ProblemAsync(moduleOff, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
    }

    // El alcance con precios sembrados (los escribe la rebanada 4; aquí, por SQL): una fase con precio, un ítem con tipo de servicio y
    // valor, y uno suelto con valor. Desarrollo 12,5 h y Diseño 4 h.
    private static readonly Guid PhaseId = Guid.CreateVersion7();
    private static readonly Guid PricedItemId = Guid.CreateVersion7();
    private static readonly Guid ServiceTypeId = Guid.CreateVersion7();

    private static async Task SeedPricedScopeAsync(Setup setup, ProjectQuotationDto quotation)
    {
        var plan = new ProjectPlan(
            quotation.Name,
            quotation.ClientRequest,
            setup.EstimatorId,
            quotation.PromisedOn,
            ProjectQuotationStage.Estimating,
            ProjectPlanScope.Create(
                [
                    new ProjectPlanPhase(
                        PhaseId, "Descubrimiento", false,
                        [
                            new ProjectPlanItem(
                                PricedItemId, "Talleres con el equipo", "Dos jornadas",
                                [new ProjectPlanEstimate(setup.Development, 12.5m), new ProjectPlanEstimate(setup.Design, 4m)],
                                ServiceTypeId, 2_000_000m),
                        ],
                        5_000_000m),
                ],
                [new ProjectPlanItem(Guid.CreateVersion7(), "Soporte", null, [], null, 1_000_000m)],
                "Supuestos del cliente",
                "Sin integraciones"));
        await SeedProjectPlanAsync(setup.Factory, quotation.Id, plan);
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static IEnumerable<string> PropertyNamesDeep(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .SelectMany(property => PropertyNamesDeep(property.Value).Prepend(property.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(PropertyNamesDeep),
        _ => [],
    };

    private static readonly string[] PricingWords = ["rate", "price", "suggested", "total", "value"];

    private static void AssertNoPricingNames(JsonElement element) =>
        Assert.DoesNotContain(
            PropertyNamesDeep(element),
            name => PricingWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));

    [Fact]
    public async Task TheListFiltersBySearchStageStatusAndLead()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var (otherLeadId, _) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Lina Líder");
        object Body(string name, Guid? lead = null) => new
        {
            clientId = setup.ClientId,
            name,
            clientRequest = "Pedido del cliente",
            leadMemberId = lead ?? setup.LeadId,
            estimatorMemberId = setup.EstimatorId,
            promisedOn = (string?)null,
        };

        var portal = await CreateAsync(setup.Manager, setup.TenantId, Body("Portal de pacientes"));
        var shop = await CreateAsync(setup.Manager, setup.TenantId, Body("Tienda en línea"));
        var intranet = await CreateAsync(setup.Manager, setup.TenantId, Body("Intranet de ventas", otherLeadId));
        // Una estándar del mismo cliente: la lista de proyectos no la trae.
        await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);
        var shopPlan = new ProjectPlan(
            shop.Name, shop.ClientRequest, setup.EstimatorId, null, ProjectQuotationStage.Pricing, ProjectPlanScope.Empty);
        await SeedProjectPlanAsync(setup.Factory, shop.Id, shopPlan);
        var url = QuotationsOf(setup.TenantId);

        async Task<JsonElement> ListAsync(string query, HttpStatusCode expected = HttpStatusCode.OK, string? evidence = null)
        {
            using var response = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}{query}", evidence: evidence);
            return await JsonOfAsync(response, expected);
        }

        static string[] Numbers(JsonElement page) =>
            [.. page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("quotationNumber").GetString()!)];

        var all = await ListAsync(string.Empty, evidence: "projects_quotation_list.json");
        Assert.Equal(3, all.GetProperty("total").GetInt32());
        Assert.Equal(
            [intranet.QuotationNumber, shop.QuotationNumber, portal.QuotationNumber], Numbers(all));
        var row = all.GetProperty("items").EnumerateArray().Last();
        Assert.Equal(
            ("Portal de pacientes", "Verde Esencial S.A.S.", "Estimating", "Draft"),
            (row.GetProperty("name").GetString(), row.GetProperty("clientName").GetString(),
                row.GetProperty("stage").GetString(), row.GetProperty("status").GetString()));
        Assert.Equal(JsonValueKind.Object, row.GetProperty("pricing").ValueKind);

        Assert.Equal([portal.QuotationNumber], Numbers(await ListAsync("?search=pacientes")));
        Assert.Equal([shop.QuotationNumber], Numbers(await ListAsync($"?search={shop.QuotationNumber}")));
        Assert.Equal([shop.QuotationNumber], Numbers(await ListAsync("?stage=Pricing")));
        Assert.Equal(2, (await ListAsync("?stage=estimating")).GetProperty("total").GetInt32());
        Assert.Equal(
            [shop.QuotationNumber, portal.QuotationNumber], Numbers(await ListAsync($"?leadMemberId={setup.LeadId}")));
        Assert.Equal(3, (await ListAsync("?status=Draft")).GetProperty("total").GetInt32());
        Assert.Equal(0, (await ListAsync("?status=Voided")).GetProperty("total").GetInt32());

        var paged = await ListAsync("?page=2&pageSize=2");
        Assert.Equal((3, 2, 2), (paged.GetProperty("total").GetInt32(), paged.GetProperty("page").GetInt32(), paged.GetProperty("pageSize").GetInt32()));
        Assert.Equal([portal.QuotationNumber], Numbers(paged));

        foreach (var (query, field) in new[] { ("?stage=Other", "stage"), ("?status=Other", "status"), ("?stage=1", "stage"), ("?sort=Other", "sort") })
        {
            using var invalid = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}{query}");
            var problem = await ProblemAsync(invalid, HttpStatusCode.UnprocessableEntity, "validation.failed");
            Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        }
    }

    // CA-2: quien sólo lee no recibe tarifa, sugerido, precio ni total por ninguna ruta de la cotización con plan. El detalle y cada
    // fila de la lista traen `pricing: null` y ni una propiedad con esos nombres, aunque el alcance guardado tenga precios. (Las rutas
    // de noviembre, que responden plan_required, las cubre ProjectPlanNovemberRoutesApiTests.)
    [Fact]
    public async Task WithOnlyReadNoRouteReturnsRatesSuggestedPricesOrTotals()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup));
        await SeedPricedScopeAsync(setup, created);
        using var reader = CreateClient(
            setup.Factory, setup.EstimatorUserId.ToString(), setup.TenantId.ToString(), ProjectReaderPermissions);

        using var detailResponse = await SendAsync(
            reader, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{created.Id}",
            evidence: "projects_quotation_detail_reader_without_pricing.json");
        using var listResponse = await SendAsync(
            reader, HttpMethod.Get, QuotationsOf(setup.TenantId), evidence: "projects_quotation_list_reader.json");

        var detail = await JsonOfAsync(detailResponse, HttpStatusCode.OK);
        var page = await JsonOfAsync(listResponse, HttpStatusCode.OK);
        var rows = page.GetProperty("items");
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("pricing").ValueKind);
        AssertNoPricingNames(detail);
        Assert.Equal(1, rows.GetArrayLength());
        Assert.All(rows.EnumerateArray(), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("pricing").ValueKind));
        // La fila trae `total` siempre, nulo sin projects.manage (spec 777): es el único nombre exceptuado, y sólo en la fila.
        Assert.All(rows.EnumerateArray(), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("total").ValueKind));
        Assert.All(
            rows.EnumerateArray().SelectMany(row => row.EnumerateObject()).Where(property => property.Name != "total"),
            property =>
            {
                Assert.DoesNotContain(PricingWords, word => property.Name.Contains(word, StringComparison.OrdinalIgnoreCase));
                AssertNoPricingNames(property.Value);
            });
        // Lo que el lector sí ve: el alcance con sus horas.
        Assert.Equal(16.5m, detail.GetProperty("progress").GetProperty("hours").GetDecimal());
        Assert.Equal("Talleres con el equipo", detail.GetProperty("scope").GetProperty("phases")[0].GetProperty("items")[0].GetProperty("text").GetString());
        // Ni el número de un precio sembrado aparece en el cuerpo, con ningún nombre.
        var raw = detail.GetRawText() + rows.GetRawText();
        foreach (var seeded in new[] { "5000000", "2000000", "1000000", "120000", "110000" })
        {
            Assert.DoesNotContain(seeded, raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task WithManageTheDetailCarriesThePricing()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup));
        await SeedPricedScopeAsync(setup, created);

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{created.Id}",
            evidence: "projects_quotation_detail_manager_with_pricing.json");

        var detail = await JsonOfAsync(response, HttpStatusCode.OK);
        var pricing = detail.GetProperty("pricing");
        var rates = pricing.GetProperty("rates");
        Assert.Equal(2, rates.GetArrayLength());
        Assert.Equal(("Desarrollo", 120_000m, 12.5m, 1_500_000m),
            (rates[0].GetProperty("roleName").GetString(), rates[0].GetProperty("hourlyRate").GetDecimal(),
                rates[0].GetProperty("hours").GetDecimal(), rates[0].GetProperty("suggested").GetDecimal()));
        Assert.Equal(("Diseño", 110_000m, 4m, 440_000m),
            (rates[1].GetProperty("roleName").GetString(), rates[1].GetProperty("hourlyRate").GetDecimal(),
                rates[1].GetProperty("hours").GetDecimal(), rates[1].GetProperty("suggested").GetDecimal()));
        Assert.Equal(1_940_000m, pricing.GetProperty("suggestedTotal").GetDecimal());
        var phase = Assert.Single(pricing.GetProperty("phases").EnumerateArray());
        Assert.Equal(
            (PhaseId, 16.5m, 1_940_000m, 5_000_000m),
            (phase.GetProperty("phaseId").GetGuid(), phase.GetProperty("hours").GetDecimal(),
                phase.GetProperty("suggested").GetDecimal(), phase.GetProperty("price").GetDecimal()));
        var items = pricing.GetProperty("items").EnumerateArray().ToArray();
        var priced = Assert.Single(items, item => item.GetProperty("itemId").GetGuid() == PricedItemId);
        Assert.Equal((ServiceTypeId, 2_000_000m), (priced.GetProperty("serviceTypeId").GetGuid(), priced.GetProperty("value").GetDecimal()));
        Assert.Contains(items, item => item.GetProperty("serviceTypeId").ValueKind == JsonValueKind.Null && item.GetProperty("value").GetDecimal() == 1_000_000m);
        // El alcance en sí no lleva dinero, ni para quien gestiona.
        AssertNoPricingNames(detail.GetProperty("scope"));
        // Y la lista del gestor trae el sugerido de la fila.
        using var listResponse = await SendAsync(setup.Manager, HttpMethod.Get, QuotationsOf(setup.TenantId));
        var row = (await JsonOfAsync(listResponse, HttpStatusCode.OK)).GetProperty("items")[0];
        Assert.Equal(1_940_000m, row.GetProperty("pricing").GetProperty("suggestedTotal").GetDecimal());
    }

    // Tarjeta 713: el sugerido de la fila es parcial si un rol con horas no tiene tarifa en la moneda de la cotización, y la fila lo dice.
    [Fact]
    public async Task TheListRowSaysWhenTheSuggestedTotalIsMissingARate()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup));
        await SeedPricedScopeAsync(setup, created);
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            var updated = await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE quotations.quotations SET currency = 'USD' WHERE id = {created.Id}", Ct);
            Assert.Equal(1, updated);
        }

        async Task<JsonElement> RowPricingAsync()
        {
            using var response = await SendAsync(setup.Manager, HttpMethod.Get, QuotationsOf(setup.TenantId));
            return (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("items")[0].GetProperty("pricing");
        }

        using var current = await SendAsync(setup.Manager, HttpMethod.Get, $"{ProjectsUrl(setup.TenantId)}/roles");
        var ids = (await JsonOfAsync(current, HttpStatusCode.OK)).EnumerateArray()
            .ToDictionary(role => role.GetProperty("name").GetString()!, role => role.GetProperty("id").GetGuid());
        async Task PutRolesAsync(object[] designRates)
        {
            using var response = await setup.Manager.PutAsJsonAsync(
                $"{ProjectsUrl(setup.TenantId)}/roles",
                new
                {
                    roles = new object[]
                    {
                        new { id = ids["Desarrollo"], name = "Desarrollo", archived = false, rates = new[] { new { currency = "USD", hourlyRate = 35m } } },
                        new { id = ids["Diseño"], name = "Diseño", archived = false, rates = designRates },
                    },
                },
                Ct);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        await PutRolesAsync([new { currency = "COP", hourlyRate = 110_000m }]);
        var partial = await RowPricingAsync();
        await PutRolesAsync([new { currency = "USD", hourlyRate = 28m }]);
        var complete = await RowPricingAsync();

        // 12,5 horas de Desarrollo a 35 y 4 de Diseño: sin tarifa en dólares no suman; con 28 suman 112.
        Assert.Equal((437.5m, true), (partial.GetProperty("suggestedTotal").GetDecimal(), partial.GetProperty("rateMissing").GetBoolean()));
        Assert.Equal((549.5m, false), (complete.GetProperty("suggestedTotal").GetDecimal(), complete.GetProperty("rateMissing").GetBoolean()));
    }
}
