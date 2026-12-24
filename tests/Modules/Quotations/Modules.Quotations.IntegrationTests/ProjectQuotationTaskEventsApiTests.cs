using System.Net;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Support.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Lo que la cotización de proyecto le dice a su tarea de estimación por el outbox (spec 2026-12-15 §2, CA-2, lado de la cotización):
/// el primer guardado con horas la pone en curso una sola vez, pasar a precio la resuelve y devolver a estimación la reabre. Soporte
/// los consume (su propia prueba); aquí se afirma el evento exacto que sale en la misma transacción que el cambio. Datos de seed del
/// harness y textos inventados.
/// </summary>
public sealed class ProjectQuotationTaskEventsApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string EstimationStarted = "quotations.project-quotation.estimation-started.v1";
    private const string ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1";
    private const string ReturnedToEstimation = "quotations.project-quotation.returned-to-estimation.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        HttpClient Estimator,
        Guid TenantId,
        Guid LeadId,
        Guid ClientId,
        Guid EstimatorId,
        Guid Development);

    // Un tenant con Proyectos y Soporte, el dueño como líder y «Tomás Rueda» como estimador por un rol propio.
    private async Task<Setup> SetUpAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Support);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        await SeedCustomRoleAsync(
            factory, tenantId, "task-reader", "Tareas y proyectos", SupportPermissions.TaskUse, QuotationsPermissions.ProjectRead,
            Modules.Projects.Application.ProjectsPermissions.Work);
        var (estimatorId, estimatorUserId) = await SeedMemberAsync(factory, tenantId, "Tomás Rueda", roles: ["task-reader"]);
        var (development, _) = await SaveProjectRolesAsync(manager, tenantId);
        var estimator = CreateClient(factory, estimatorUserId.ToString(), tenantId.ToString(), ProjectReaderPermissions);
        return new Setup(factory, manager, estimator, tenantId, leadId, clientId, estimatorId, development);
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
                estimatorMemberId = setup.LeadId,
                promisedOn = "2027-02-01",
            });

    // Una tarea de estimación para Tomás: la cotización queda en la versión siguiente.
    private static async Task<Guid> EstimationTaskAsync(Setup setup, Guid quotationId)
    {
        using var response = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotationId}/tasks",
            new
            {
                clientRequestId = Guid.CreateVersion7(),
                title = "Estimar alcance y horas",
                detail = (string?)null,
                assigneeMemberId = setup.EstimatorId,
                dueOn = (string?)null,
                isEstimation = true,
            });
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    // Un alcance de un ítem; sin horas si no se pide un rol.
    private static object Scope(Guid? roleId, decimal hours = 8m) => new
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
                        detail = (string?)null,
                        estimates = roleId is { } role ? new object[] { new { roleId = role, hours } } : [],
                    },
                },
            },
        },
        items = Array.Empty<object>(),
        assumptions = string.Empty,
        exclusions = string.Empty,
    };

    private static async Task<long> VersionAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("version").GetInt64();
    }

    // Los eventos de un nombre que hablan de esta cotización, con su payload.
    private static async Task<IReadOnlyList<JsonElement>> EventsOfAsync(QepApiFactory factory, string eventName, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, eventName))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.Clone())
            .Where(payload => payload.GetProperty("quotationId").GetGuid() == quotationId)];

    [Fact]
    public async Task TheFirstScopeSaveWithHoursPublishesEstimationStartedOnce()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var estimatorClient = setup.Estimator;
        var created = await NewQuotationAsync(setup);
        var withoutTask = await NewQuotationAsync(setup);
        var taskId = await EstimationTaskAsync(setup, created.Id);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";

        // Sin horas: se guarda y no pasa nada.
        using var empty = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", Scope(null), ifMatch: "2");
        Assert.Equal(3L, await VersionAsync(empty));
        Assert.Empty(await EventsOfAsync(setup.Factory, EstimationStarted, created.Id));

        // Con horas: exactamente un evento, con el contrato escrito a mano.
        using var started = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", Scope(setup.Development), ifMatch: "3");
        Assert.Equal(4L, await VersionAsync(started));
        var published = Assert.Single(await EventsOfAsync(setup.Factory, EstimationStarted, created.Id));
        Assert.Equal(
            ["estimationTaskId", "occurredAt", "quotationId", "tenantId", "version"],
            published.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(setup.TenantId, published.GetProperty("tenantId").GetGuid());
        Assert.Equal(taskId, published.GetProperty("estimationTaskId").GetGuid());
        Assert.Equal(4L, published.GetProperty("version").GetInt64());

        // Un segundo guardado con horas no repite el aviso.
        using var again = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", Scope(setup.Development, 10m), ifMatch: "4");
        Assert.Equal(5L, await VersionAsync(again));
        Assert.Single(await EventsOfAsync(setup.Factory, EstimationStarted, created.Id));

        // Sin tarea de estimación, ninguno.
        using var noTask = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{withoutTask.Id}/scope",
            Scope(setup.Development),
            ifMatch: "1");
        Assert.Equal(2L, await VersionAsync(noTask));
        Assert.Empty(await EventsOfAsync(setup.Factory, EstimationStarted, withoutTask.Id));
    }

    [Fact]
    public async Task SubmittingCarriesTheEstimationTaskAndReturningPublishesItsEvent()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var estimatorClient = setup.Estimator;
        var created = await NewQuotationAsync(setup);
        var withoutTask = await NewQuotationAsync(setup);
        var taskId = await EstimationTaskAsync(setup, created.Id);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var plainUrl = $"{QuotationsOf(setup.TenantId)}/{withoutTask.Id}";
        using var saved = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/scope", Scope(setup.Development), ifMatch: "2");
        Assert.Equal(3L, await VersionAsync(saved));

        using var submitted = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/submit-scope", ifMatch: "3");
        Assert.Equal(4L, await VersionAsync(submitted));
        var scopeSubmitted = Assert.Single(await EventsOfAsync(setup.Factory, ScopeSubmitted, created.Id));
        Assert.Equal(taskId, scopeSubmitted.GetProperty("estimationTaskId").GetGuid());
        Assert.Equal(4L, scopeSubmitted.GetProperty("version").GetInt64());
        // Lo que la campanita ya leía sigue en su sitio.
        Assert.Equal(created.QuotationNumber, scopeSubmitted.GetProperty("quotationNumber").GetString());
        Assert.Equal(setup.LeadId, scopeSubmitted.GetProperty("leadMemberId").GetGuid());

        using var returned = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/return-to-estimation", new { note = "Revisa las horas" }, ifMatch: "4");
        Assert.Equal(5L, await VersionAsync(returned));
        var back = Assert.Single(await EventsOfAsync(setup.Factory, ReturnedToEstimation, created.Id));
        Assert.Equal(
            ["estimationTaskId", "occurredAt", "quotationId", "tenantId", "version"],
            back.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(taskId, back.GetProperty("estimationTaskId").GetGuid());
        Assert.Equal(5L, back.GetProperty("version").GetInt64());

        // Sin tarea de estimación, pasar a precio trae el campo en null y devolver no publica nada.
        using var plainSaved = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{plainUrl}/scope", Scope(setup.Development), ifMatch: "1");
        await VersionAsync(plainSaved);
        using var plainSubmitted = await SendAsync(setup.Manager, HttpMethod.Post, $"{plainUrl}/submit-scope", ifMatch: "2");
        await VersionAsync(plainSubmitted);
        var plainEvent = Assert.Single(await EventsOfAsync(setup.Factory, ScopeSubmitted, withoutTask.Id));
        Assert.Equal(JsonValueKind.Null, plainEvent.GetProperty("estimationTaskId").ValueKind);
        using var plainReturned = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{plainUrl}/return-to-estimation", new { note = (string?)null }, ifMatch: "3");
        await VersionAsync(plainReturned);
        Assert.Empty(await EventsOfAsync(setup.Factory, ReturnedToEstimation, withoutTask.Id));
    }
}
