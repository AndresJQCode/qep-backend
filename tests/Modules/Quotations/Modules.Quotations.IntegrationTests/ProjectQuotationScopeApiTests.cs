using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El alcance, las etapas, el aviso, el historial y anular de la cotización de proyecto con plan por HTTP (spec 2026-12-15 §2),
/// contra Postgres real: quién edita el alcance (CA-1), que guardar conserve los precios por id (CA-3) y que «Pasar a precio» diga
/// qué falta y avise una vez (CA-4). Cada prueba prende <c>projects</c> en su propio tenant. Datos de seed del harness y textos
/// inventados.
/// </summary>
public sealed class ProjectQuotationScopeApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        HttpClient Estimator,
        HttpClient OtherReader,
        Guid TenantId,
        Guid LeadId,
        Guid ClientId,
        Guid EstimatorId,
        Guid Development,
        Guid Design);

    // Un tenant con el módulo prendido, roles guardados, el dueño como líder (gestor), un estimador y otro compañero que sólo leen.
    private async Task<Setup> SetUpAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, estimatorUserId) = await SeedMemberAsync(factory, tenantId, "Estela Estimadora");
        var (_, otherUserId) = await SeedMemberAsync(factory, tenantId, "Otto Otro");
        var (development, design) = await SaveProjectRolesAsync(manager, tenantId);
        var estimator = CreateClient(factory, estimatorUserId.ToString(), tenantId.ToString(), ProjectReaderPermissions);
        var otherReader = CreateClient(factory, otherUserId.ToString(), tenantId.ToString(), ProjectReaderPermissions);
        return new Setup(
            factory, manager, estimator, otherReader, tenantId, leadId, clientId, estimatorId, development, design);
    }

    private static string QuotationsOf(Guid tenantId) => $"{ProjectsUrl(tenantId)}/quotations";

    private static Task<ProjectQuotationDto> NewQuotationAsync(Setup setup) =>
        CreateAsync(
            setup.Manager,
            setup.TenantId,
            new
            {
                clientId = setup.ClientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = "2027-02-01",
            });

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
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
        [.. (await OutboxMessagesAsync(factory, "platform.audit.recorded.v1"))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("action").GetString()!)];

    // El alcance de la mesa 3: una fase con dos ítems (uno sin estimar), una fase opcional y un ítem suelto.
    private static object ScopeBody(Setup setup, Guid? roleId = null, bool complete = false) => new
    {
        phases = new object[]
        {
            new
            {
                id = Guid.CreateVersion7(),
                name = "Descubrimiento",
                optional = false,
                items = new object[]
                {
                    new
                    {
                        id = Guid.CreateVersion7(),
                        text = "Talleres con el equipo",
                        detail = "Dos jornadas",
                        estimates = new object[]
                        {
                            new { roleId = roleId ?? setup.Development, hours = 12.5m },
                            new { roleId = setup.Design, hours = 4m },
                        },
                    },
                    new
                    {
                        id = Guid.CreateVersion7(),
                        text = "Entrevistas",
                        detail = (string?)null,
                        estimates = complete
                            ? new object[] { new { roleId = setup.Design, hours = 3m } }
                            : Array.Empty<object>(),
                    },
                },
            },
            new
            {
                id = Guid.CreateVersion7(),
                name = "Integraciones",
                optional = true,
                items = new object[]
                {
                    new
                    {
                        id = Guid.CreateVersion7(),
                        text = "Pasarela de pagos",
                        detail = (string?)null,
                        estimates = new object[] { new { roleId = setup.Development, hours = 8m } },
                    },
                },
            },
        },
        items = new object[]
        {
            new
            {
                id = Guid.CreateVersion7(),
                text = "Capacitación",
                detail = (string?)null,
                estimates = new object[] { new { roleId = setup.Design, hours = 2.5m } },
            },
        },
        assumptions = "El cliente entrega los textos.",
        exclusions = "Sin integraciones con el ERP.",
    };

    [Fact]
    public async Task TheEstimatorEditsTheScopeWithOnlyRead()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var body = ScopeBody(setup);

        using var response = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", body, "projects_quotation_scope_saved_by_estimator.json", ifMatch: "1");

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        var saved = JsonSerializer.Deserialize<ProjectQuotationDto>(text, JsonSerializerOptions.Web)!;
        Assert.Equal("\"2\"", response.Headers.ETag?.Tag);
        Assert.Equal((2L, "Estimating", "Draft"), (saved.Version, saved.Stage, saved.Status));
        Assert.Null(saved.Pricing);
        Assert.Equal(["Descubrimiento", "Integraciones"], saved.Scope.Phases.Select(phase => phase.Name));
        Assert.Equal(
            ["Talleres con el equipo", "Entrevistas"], saved.Scope.Phases[0].Items.Select(item => item.Text));
        Assert.True(saved.Scope.Phases[1].Optional);
        Assert.Equal(["Capacitación"], saved.Scope.Items.Select(item => item.Text));
        Assert.Equal(("El cliente entrega los textos.", "Sin integraciones con el ERP."), (saved.Scope.Assumptions, saved.Scope.Exclusions));
        Assert.Equal((2, 4, 27m, 1), (saved.Progress.Phases, saved.Progress.Items, saved.Progress.Hours, saved.Progress.ItemsWithoutEstimate));
        Assert.Equal(
            [new ProjectPlanGapDto("ItemWithoutEstimate", saved.Scope.Phases[0].Id, 1)], saved.Missing);
        Assert.Equal(["EditScope", "SubmitScope", "Comment"], saved.AllowedActions);

        // Lo guardado es lo que se lee, y guardar el alcance no deja fila de historial pero sí su auditoría.
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var detail = await JsonOfAsync(fetched, HttpStatusCode.OK);
        Assert.Equal(2, detail.GetProperty("version").GetInt64());
        Assert.Equal(
            ["Descubrimiento", "Integraciones"],
            detail.GetProperty("scope").GetProperty("phases").EnumerateArray().Select(phase => phase.GetProperty("name").GetString()));
        Assert.Equal(["Created"], await HistoryOfAsync(setup.Factory, created.Id));
        Assert.Contains("quotation.project.scope_saved", await AuditActionsOfAsync(setup.Factory, created.Id));
    }

    [Fact]
    public async Task AnotherReaderGets403()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";

        using var response = await SendAsync(
            setup.OtherReader,
            HttpMethod.Put,
            $"{url}/scope",
            ScopeBody(setup),
            "projects_quotation_scope_other_reader_forbidden.json",
            ifMatch: "1");

        await ProblemAsync(response, HttpStatusCode.Forbidden, "authorization.denied");
        // El alcance sigue igual: nada se guardó.
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var detail = await JsonOfAsync(fetched, HttpStatusCode.OK);
        Assert.Equal(1, detail.GetProperty("version").GetInt64());
        Assert.Equal(0, detail.GetProperty("scope").GetProperty("phases").GetArrayLength());
        Assert.DoesNotContain("quotation.project.scope_saved", await AuditActionsOfAsync(setup.Factory, created.Id));
    }

    [Fact]
    public async Task SavingTheScopeKeepsPricingByIdAndIgnoresTheBody()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var (phaseF, phaseG) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (movedItem, removedItem, newItem) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var serviceType = Guid.CreateVersion7();
        // Los precios los escribe una rebanada que todavía no existe: se siembran por SQL, con la estructura que el estimador va a mover.
        await SeedProjectPlanAsync(
            setup.Factory,
            created.Id,
            new ProjectPlan(
                created.Name,
                created.ClientRequest,
                setup.EstimatorId,
                created.PromisedOn,
                ProjectQuotationStage.Estimating,
                ProjectPlanScope.Create(
                    [
                        new ProjectPlanPhase(
                            phaseF, "Descubrimiento", false,
                            [new ProjectPlanItem(movedItem, "Talleres", null, [new ProjectPlanEstimate(setup.Development, 4m)], serviceType, 2_000_000m)],
                            5_000_000m),
                    ],
                    [new ProjectPlanItem(removedItem, "Soporte", null, [], null, 1_000_000m)],
                    string.Empty,
                    string.Empty)));

        // JSON crudo: la fase renombrada, el ítem movido a una fase nueva, uno quitado y uno nuevo, y precios, valores y tipos de
        // servicio que el cuerpo no tiene derecho a traer.
        var body = new
        {
            phases = new object[]
            {
                new { id = phaseF, name = "Descubrimiento v2", optional = false, price = 1m, items = Array.Empty<object>() },
                new
                {
                    id = phaseG,
                    name = "Construcción",
                    optional = false,
                    price = 7_777m,
                    items = new object[]
                    {
                        new
                        {
                            id = movedItem,
                            text = "Talleres",
                            detail = (string?)null,
                            estimates = new object[] { new { roleId = setup.Development, hours = 4m } },
                            value = 9m,
                            serviceTypeId = Guid.CreateVersion7(),
                        },
                    },
                },
            },
            items = new object[]
            {
                new { id = newItem, text = "Reunión", detail = (string?)null, estimates = Array.Empty<object>(), value = 8_888m },
            },
            assumptions = string.Empty,
            exclusions = string.Empty,
        };

        using var saved = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", body, "projects_quotation_scope_keeps_pricing.json", ifMatch: "1");
        await JsonOfAsync(saved, HttpStatusCode.OK);

        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var pricing = (await JsonOfAsync(fetched, HttpStatusCode.OK)).GetProperty("pricing");
        var phases = pricing.GetProperty("phases").EnumerateArray().ToDictionary(
            phase => phase.GetProperty("phaseId").GetGuid(),
            phase => phase.GetProperty("price"));
        Assert.Equal(5_000_000m, phases[phaseF].GetDecimal());
        Assert.Equal(JsonValueKind.Null, phases[phaseG].ValueKind);
        var items = pricing.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("itemId").GetGuid());
        Assert.Equal(new[] { movedItem, newItem }.Order(), items.Keys.Order());
        Assert.Equal(
            (serviceType, 2_000_000m),
            (items[movedItem].GetProperty("serviceTypeId").GetGuid(), items[movedItem].GetProperty("value").GetDecimal()));
        Assert.Equal(JsonValueKind.Null, items[newItem].GetProperty("value").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[newItem].GetProperty("serviceTypeId").ValueKind);
        Assert.False(items.ContainsKey(removedItem));
    }

    [Fact]
    public async Task ARoleOfAnotherTenantIs422RoleInvalid()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";

        using var response = await SendAsync(
            setup.Estimator,
            HttpMethod.Put,
            $"{url}/scope",
            ScopeBody(setup, roleId: Guid.CreateVersion7()),
            "projects_quotation_scope_role_invalid.json",
            ifMatch: "1");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.role_invalid");
        Assert.Equal(
            ["phases[0].items[0].estimates[0].roleId"],
            problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        Assert.Equal(1, (await JsonOfAsync(fetched, HttpStatusCode.OK)).GetProperty("version").GetInt64());
    }

    private const string ScopeSubmittedEvent = "quotations.project-quotation.scope-submitted.v1";

    private static async Task<IReadOnlyList<JsonElement>> SubmittedEventsOfAsync(QepApiFactory factory, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, ScopeSubmittedEvent))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.Clone())
            .Where(payload => payload.GetProperty("quotationId").GetGuid() == quotationId)];

    [Fact]
    public async Task SubmittingAnIncompleteScopeSaysWhatIsMissing()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var saved = await SendAsync(setup.Estimator, HttpMethod.Put, $"{url}/scope", ScopeBody(setup), ifMatch: "1");
        await JsonOfAsync(saved, HttpStatusCode.OK);

        using var response = await SendAsync(
            setup.Estimator, HttpMethod.Post, $"{url}/submit-scope", evidence: "projects_quotation_submit_incomplete.json", ifMatch: "2");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.scope_incomplete");
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var detail = await JsonOfAsync(fetched, HttpStatusCode.OK);
        // Lo que el 422 dice que falta es lo mismo que el detalle trae en missing[], y la cotización no se movió.
        var missing = problem.GetProperty("missing").EnumerateArray().Single();
        Assert.Equal(
            ("ItemWithoutEstimate", detail.GetProperty("scope").GetProperty("phases")[0].GetProperty("id").GetGuid(), 1),
            (missing.GetProperty("code").GetString(), missing.GetProperty("phaseId").GetGuid(), missing.GetProperty("count").GetInt32()));
        Assert.Equal(
            detail.GetProperty("missing").EnumerateArray().Single().GetRawText(), missing.GetRawText());
        Assert.Equal(("Estimating", 2), (detail.GetProperty("stage").GetString(), detail.GetProperty("version").GetInt32()));
        Assert.Empty(await SubmittedEventsOfAsync(setup.Factory, created.Id));
        Assert.Equal(["Created"], await HistoryOfAsync(setup.Factory, created.Id));
    }

    [Fact]
    public async Task SubmittingACompleteScopeMovesToPricingAndPublishesOneEvent()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var saved = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", ScopeBody(setup, complete: true), ifMatch: "1");
        await JsonOfAsync(saved, HttpStatusCode.OK);

        using var response = await SendAsync(
            setup.Estimator, HttpMethod.Post, $"{url}/submit-scope", evidence: "projects_quotation_submitted.json", ifMatch: "2");

        var submitted = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("\"3\"", response.Headers.ETag?.Tag);
        Assert.Equal(("Pricing", 3), (submitted.GetProperty("stage").GetString(), submitted.GetProperty("version").GetInt32()));
        Assert.Equal(["Comment"], submitted.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        Assert.Equal(JsonValueKind.Null, submitted.GetProperty("pricing").ValueKind);
        Assert.Equal(["Created", "ScopeSubmitted"], await HistoryOfAsync(setup.Factory, created.Id));
        Assert.Contains("quotation.project.scope_submitted", await AuditActionsOfAsync(setup.Factory, created.Id));
        var published = Assert.Single(await SubmittedEventsOfAsync(setup.Factory, created.Id));
        Assert.Equal(
            (setup.TenantId, setup.LeadId, setup.EstimatorId, 3),
            (published.GetProperty("tenantId").GetGuid(), published.GetProperty("leadMemberId").GetGuid(),
                published.GetProperty("submittedByMemberId").GetGuid(), published.GetProperty("version").GetInt32()));
        Assert.Equal(
            (created.QuotationNumber, "Portal de pacientes"),
            (published.GetProperty("quotationNumber").GetString(), published.GetProperty("name").GetString()));

        // Fuera de la etapa de estimación ni se guarda el alcance ni se repite el aviso.
        using var saveAgain = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", ScopeBody(setup, complete: true), ifMatch: "3");
        using var submitAgain = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/submit-scope", ifMatch: "3");
        await ProblemAsync(saveAgain, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        await ProblemAsync(submitAgain, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        Assert.Single(await SubmittedEventsOfAsync(setup.Factory, created.Id));
    }
}
