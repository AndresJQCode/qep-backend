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
        var (estimatorId, estimatorUserId) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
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

    // Tarjeta 798. Dos fases sin ítems, cada una con su duración: null se escribe en el cuerpo y «sin la clave» se omite.
    private static object PhasesBody(params Dictionary<string, object?>[] phases) =>
        new { phases, items = Array.Empty<object>(), assumptions = "", exclusions = "" };

    private static Dictionary<string, object?> Phase(Guid id, string name) =>
        new() { ["id"] = id, ["name"] = name, ["optional"] = false, ["items"] = Array.Empty<object>() };

    private static Dictionary<string, object?> Lasting(Guid id, string name, object? days)
    {
        var phase = Phase(id, name);
        phase["durationBusinessDays"] = days;
        return phase;
    }

    [Fact]
    public async Task TheDurationOfAPhaseIsSavedKeptAndCleared()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var phaseId = Guid.CreateVersion7();

        async Task<JsonElement> SaveAsync(Dictionary<string, object?> phase, string version)
        {
            using var response = await SendAsync(
                setup.Estimator, HttpMethod.Put, $"{url}/scope", PhasesBody(phase), ifMatch: version);
            var saved = await JsonOfAsync(response, HttpStatusCode.OK);
            return saved.GetProperty("scope").GetProperty("phases")[0].GetProperty("durationBusinessDays");
        }

        Assert.Equal(10, (await SaveAsync(Lasting(phaseId, "Descubrimiento", 10), "1")).GetInt32());
        Assert.Equal(10, (await SaveAsync(Phase(phaseId, "Descubrimiento y diseño"), "2")).GetInt32());
        Assert.Equal(JsonValueKind.Null, (await SaveAsync(Lasting(phaseId, "Descubrimiento", null), "3")).ValueKind);
    }

    [Fact]
    public async Task ADurationOutOfRangeMarksItsPhase()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);

        using var response = await SendAsync(
            setup.Estimator,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{created.Id}/scope",
            PhasesBody(
                Lasting(Guid.CreateVersion7(), "Descubrimiento", 10), Lasting(Guid.CreateVersion7(), "Construcción", 1001)),
            ifMatch: "1");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(
            ["phases[1].durationBusinessDays"],
            problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
    }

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
    public async Task AnotherReaderWithAnInvalidBodyGets403NotTheValidationError()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);

        // Quien no puede editar el alcance no se entera de qué campos fallan: la autorización va antes que el cuerpo.
        using var response = await SendAsync(
            setup.OtherReader,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{created.Id}/scope",
            new { },
            "projects_quotation_scope_other_reader_invalid_body_forbidden.json",
            ifMatch: "1");

        await ProblemAsync(response, HttpStatusCode.Forbidden, "authorization.denied");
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

    // El camino hasta «en precio»: el estimador guarda un alcance completo (versión 2) y lo pasa a precio (versión 3).
    private static async Task PassToPricingAsync(Setup setup, string url)
    {
        using var saved = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", ScopeBody(setup, complete: true), ifMatch: "1");
        await JsonOfAsync(saved, HttpStatusCode.OK);
        using var submitted = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/submit-scope", ifMatch: "2");
        await JsonOfAsync(submitted, HttpStatusCode.OK);
    }

    [Fact]
    public async Task ReturningToEstimationReopensTheScope()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        await PassToPricingAsync(setup, url);
        var note = new { note = "Falta el módulo de pagos." };

        using var forbidden = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/return-to-estimation", note, ifMatch: "3");
        using var returned = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/return-to-estimation", note, "projects_quotation_returned_to_estimation.json", ifMatch: "3");
        using var again = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/return-to-estimation", note, ifMatch: "4");

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var detail = await JsonOfAsync(returned, HttpStatusCode.OK);
        Assert.Equal("\"4\"", returned.Headers.ETag?.Tag);
        Assert.Equal(("Estimating", 4), (detail.GetProperty("stage").GetString(), detail.GetProperty("version").GetInt32()));
        Assert.Contains(
            "EditScope", detail.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        await ProblemAsync(again, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        // Lo guardado: la fila de historial lleva la nota y el estimador puede editar de nuevo.
        Assert.Equal(["Created", "ScopeSubmitted", "ReturnedToEstimation"], await HistoryOfAsync(setup.Factory, created.Id));
        using var history = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/history");
        var entries = (await JsonOfAsync(history, HttpStatusCode.OK)).EnumerateArray().ToArray();
        Assert.Contains("Falta el módulo de pagos.", entries.First().GetProperty("details").GetString(), StringComparison.Ordinal);
        Assert.Contains("quotation.project.returned_to_estimation", await AuditActionsOfAsync(setup.Factory, created.Id));
        using var reopened = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", ScopeBody(setup, complete: true), ifMatch: "4");
        await JsonOfAsync(reopened, HttpStatusCode.OK);
    }

    [Fact]
    public async Task VoidingNeedsTheCurrentVersionAndFreezesTheQuotation()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var header = new
        {
            name = "Portal de pacientes v2",
            clientRequest = "Un portal con citas.",
            leadMemberId = setup.LeadId,
            estimatorMemberId = setup.EstimatorId,
            promisedOn = (string?)null,
        };
        using var edited = await SendAsync(setup.Manager, HttpMethod.Put, url, header, ifMatch: "1");
        await JsonOfAsync(edited, HttpStatusCode.OK);

        using var stale = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/void", ifMatch: "1");
        using var withoutIfMatch = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/void");
        using var voided = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/void", evidence: "projects_quotation_voided.json", ifMatch: "2");

        await ProblemAsync(stale, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        await ProblemAsync(withoutIfMatch, HttpStatusCode.PreconditionRequired, "precondition.if_match_required");
        var detail = await JsonOfAsync(voided, HttpStatusCode.OK);
        Assert.Equal(("Voided", 3), (detail.GetProperty("status").GetString(), detail.GetProperty("version").GetInt32()));
        Assert.Equal(["Comment", "Duplicate"], detail.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        Assert.Equal(["Created", "Edited", "Voided"], await HistoryOfAsync(setup.Factory, created.Id));
        Assert.Contains("quotation.quotation.voided", await AuditActionsOfAsync(setup.Factory, created.Id));
        // Una anulada queda de sólo lectura: ni el alcance ni la cabecera se pueden tocar.
        using var scope = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", ScopeBody(setup), ifMatch: "3");
        using var headerAgain = await SendAsync(setup.Manager, HttpMethod.Put, url, header, ifMatch: "3");
        await ProblemAsync(scope, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        await ProblemAsync(headerAgain, HttpStatusCode.UnprocessableEntity, "quotation.quotation.not_editable");
    }

    [Fact]
    public async Task TheHistoryListsTheMilestonesWithoutScopeSaves()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = setup.OtherReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var edited = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            url,
            new
            {
                name = "Portal de pacientes v2",
                clientRequest = "Un portal con citas.",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = (string?)null,
            },
            ifMatch: "1");
        await JsonOfAsync(edited, HttpStatusCode.OK);
        // Dos guardados del alcance (versiones 3 y 4), «Pasar a precio» (5) y devolver (6).
        foreach (var version in new[] { "2", "3" })
        {
            using var saved = await SendAsync(
                setup.Estimator, HttpMethod.Put, $"{url}/scope", ScopeBody(setup, complete: true), ifMatch: version);
            await JsonOfAsync(saved, HttpStatusCode.OK);
        }

        using var submitted = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/submit-scope", ifMatch: "4");
        await JsonOfAsync(submitted, HttpStatusCode.OK);
        using var returned = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/return-to-estimation", new { note = "Revisa las horas." }, ifMatch: "5");
        await JsonOfAsync(returned, HttpStatusCode.OK);

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{url}/history", evidence: "projects_quotation_history.json");

        var entries = (await JsonOfAsync(response, HttpStatusCode.OK)).EnumerateArray().ToArray();
        // La línea de tiempo trae lo más reciente primero, como la de las cotizaciones de noviembre.
        Assert.Equal(
            ["ReturnedToEstimation", "ScopeSubmitted", "Edited", "Created"],
            entries.Select(entry => entry.GetProperty("eventType").GetString()));
        // Las filas de quien gestiona traen su correo; el resumen dice qué cambió, no los valores.
        Assert.All(
            entries.Where(entry => entry.GetProperty("memberId").GetGuid() == setup.LeadId),
            entry => Assert.False(string.IsNullOrEmpty(entry.GetProperty("memberEmail").GetString())));
        Assert.Contains("el nombre del proyecto", entries[2].GetProperty("details").GetString(), StringComparison.Ordinal);
        using var asReader = await SendAsync(setup.OtherReader, HttpMethod.Get, $"{url}/history");
        Assert.Equal(HttpStatusCode.OK, asReader.StatusCode);
    }
}
