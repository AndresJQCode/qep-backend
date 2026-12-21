using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Support.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Las tareas que se generan desde una cotización de proyecto por HTTP (spec 2026-12-15 §2), contra Postgres real y con el módulo de
/// Soporte de verdad: la tarea nace en Soporte con su origen (CA-1), un reintento con la misma clave no la duplica, sólo se ofrece y se
/// acepta a quien recibe tareas y tiene <c>projects.read</c> (CA-4) y con <c>support</c> apagado la cotización sigue funcionando (CA-5).
/// Los miembros se siembran con roles propios en la base: lo que mide el candidato es su rol, no los permisos del stub. Datos de seed
/// del harness y textos inventados.
/// </summary>
public sealed class ProjectQuotationTasksApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        HttpClient SupportReader,
        Guid TenantId,
        Guid LeadId,
        Guid ClientId,
        Guid TomasId,
        Guid TomasUserId,
        Guid CamilaId,
        Guid CamilaUserId,
        Guid Development);

    // Un tenant con Proyectos (y Soporte, si se pide), el dueño como líder y dos miembros que reciben tareas y leen Proyectos por un
    // rol propio: «Tomás Rueda» y «Camila Ortiz».
    private Task<Setup> SetUpAsync(bool supportOn = true) => SetUpAsync(sharedHost, supportOn);

    internal static async Task<Setup> SetUpAsync(SharedQuotationsHost sharedHost, bool supportOn = true)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        if (supportOn)
        {
            await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Support);
        }
        else
        {
            await DisableModuleAsync(factory, tenantId, TenantModuleKeys.Support);
        }

        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        await SeedCustomRoleAsync(
            factory, tenantId, "task-reader", "Tareas y proyectos", SupportPermissions.TaskUse, QuotationsPermissions.ProjectRead,
            Modules.Projects.Application.ProjectsPermissions.Work);
        var (tomasId, tomasUserId) = await SeedMemberAsync(factory, tenantId, "Tomás Rueda", roles: ["task-reader"]);
        var (camilaId, camilaUserId) = await SeedMemberAsync(factory, tenantId, "Camila Ortiz", roles: ["task-reader"]);
        var (development, _) = await SaveProjectRolesAsync(manager, tenantId);
        var supportReader = CreateClient(
            factory, ownerUserId.ToString(), tenantId.ToString(), SupportPermissions.Read, SupportPermissions.Manage);
        return new Setup(
            factory, manager, supportReader, tenantId, leadId, clientId, tomasId, tomasUserId, camilaId, camilaUserId, development);
    }

    internal static string QuotationsOf(Guid tenantId) => $"{ProjectsUrl(tenantId)}/quotations";

    internal static Task<ProjectQuotationDto> NewQuotationAsync(Setup setup) =>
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

    internal static object TaskBody(
        Guid clientRequestId, Guid assigneeId, bool isEstimation = false, string? dueOn = null) => new
    {
        clientRequestId,
        title = isEstimation ? "Estimar alcance y horas" : "Revisar la documentación de la API de agendas",
        detail = isEstimation ? (string?)null : "Confirmar que los endpoints de citas están documentados.",
        assigneeMemberId = assigneeId,
        dueOn = dueOn ?? Iso(TodayInBogota().AddDays(7)),
        isEstimation,
    };

    internal static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    internal static async Task<IReadOnlyList<string>> AuditActionsOfAsync(QepApiFactory factory, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, "platform.audit.recorded.v1"))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("action").GetString()!)];

    [Fact]
    public async Task TheLeadGeneratesATaskThatShowsInTheQuotationAndInTasks()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var body = TaskBody(Guid.CreateVersion7(), setup.TomasId);

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", body, "projects_quotation_task_created.json");

        var task = await JsonOfAsync(response, HttpStatusCode.Created);
        var taskId = task.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/tenants/{setup.TenantId}/support/tickets/{taskId}", response.Headers.Location?.ToString());
        Assert.Equal("Pending", task.GetProperty("state").GetString());
        Assert.False(task.GetProperty("isEstimation").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(task.GetProperty("number").GetString()));
        Assert.Equal("Revisar la documentación de la API de agendas", task.GetProperty("title").GetString());
        Assert.Equal(setup.TomasId, task.GetProperty("assigneeMemberId").GetGuid());
        Assert.Equal("Tomás Rueda", task.GetProperty("assigneeName").GetString());
        Assert.Equal(Iso(TodayInBogota().AddDays(7)), task.GetProperty("dueOn").GetString());
        Assert.Equal(JsonValueKind.Null, task.GetProperty("doneAt").ValueKind);

        // Sale en la cotización...
        using var listed = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{url}/tasks", evidence: "projects_quotation_tasks_list.json");
        var list = await JsonOfAsync(listed, HttpStatusCode.OK);
        Assert.Equal([taskId], list.GetProperty("tasks").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()));
        Assert.Contains(
            setup.TomasId,
            list.GetProperty("assignees").EnumerateArray().Select(row => row.GetProperty("memberId").GetGuid()));

        // ...y en «Tareas», con su enlace de vuelta a la cotización.
        using var ticket = await SendAsync(
            setup.SupportReader, HttpMethod.Get, $"/api/v1/tenants/{setup.TenantId}/support/tickets/{taskId}");
        var detail = await JsonOfAsync(ticket, HttpStatusCode.OK);
        var origin = detail.GetProperty("origin");
        Assert.Equal("ProjectQuotation", origin.GetProperty("kind").GetString());
        Assert.Equal(created.Id, origin.GetProperty("id").GetGuid());
        Assert.Equal($"{created.QuotationNumber} · Portal de pacientes", origin.GetProperty("label").GetString());

        // Una tarea común no cambia la cotización (D-4) pero deja su auditoría.
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        Assert.Equal(created.Version, (await JsonOfAsync(fetched, HttpStatusCode.OK)).GetProperty("version").GetInt64());
        Assert.Contains("quotation.project.task_created", await AuditActionsOfAsync(setup.Factory, created.Id));
    }

    [Fact]
    public async Task RetryingWithTheSameKeyDoesNotDuplicate()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var other = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var body = TaskBody(Guid.CreateVersion7(), setup.TomasId);

        using var first = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/tasks", body);
        using var retry = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", body, "projects_quotation_task_retry_same_task.json");

        var firstTask = await JsonOfAsync(first, HttpStatusCode.Created);
        var retried = await JsonOfAsync(retry, HttpStatusCode.Created);
        Assert.Equal(firstTask.GetProperty("id").GetGuid(), retried.GetProperty("id").GetGuid());
        Assert.Equal(firstTask.GetProperty("number").GetString(), retried.GetProperty("number").GetString());
        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        Assert.Single((await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
        // El reintento no repite la auditoría: sólo hubo un alta.
        Assert.Single(await AuditActionsOfAsync(setup.Factory, created.Id), action => action == "quotation.project.task_created");

        // La misma clave con otra cotización no es la misma tarea: 422 en el campo, y la otra cotización no recibe ninguna.
        using var taken = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{other.Id}/tasks", body);
        var problem = await ProblemAsync(taken, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("clientRequestId", out _));
        using var otherListed = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{other.Id}/tasks");
        Assert.Empty((await JsonOfAsync(otherListed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
    }

    [Fact]
    public async Task OnlyWhoReceivesTasksAndReadsProjectsIsOfferedAndAccepted()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        await SeedCustomRoleAsync(setup.Factory, setup.TenantId, "task-only", "Sólo tareas", SupportPermissions.TaskUse);
        await SeedCustomRoleAsync(
            setup.Factory, setup.TenantId, "projects-only", "Sólo proyectos", QuotationsPermissions.ProjectRead);
        var (withoutProjects, _) = await SeedMemberAsync(
            setup.Factory, setup.TenantId, "Beatriz Bernal", roles: ["task-only"]);
        var (withoutTasks, _) = await SeedMemberAsync(
            setup.Factory, setup.TenantId, "Carlos Cardona", roles: ["projects-only"]);
        var (suspended, _) = await SeedMemberAsync(
            setup.Factory, setup.TenantId, "Sergio Suspendido", state: "Suspended", roles: ["task-reader"]);
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";

        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        var offered = (await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("assignees").EnumerateArray()
            .Select(row => row.GetProperty("memberId").GetGuid())
            .ToArray();

        Assert.Contains(setup.TomasId, offered);
        Assert.Contains(setup.CamilaId, offered);
        Assert.DoesNotContain(withoutProjects, offered);
        Assert.DoesNotContain(withoutTasks, offered);
        Assert.DoesNotContain(suspended, offered);

        foreach (var (assignee, evidence) in new[]
        {
            (withoutProjects, "projects_quotation_task_assignee_invalid.json"),
            (withoutTasks, null),
            (suspended, null),
        })
        {
            using var rejected = await SendAsync(
                setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), assignee), evidence);
            var problem = await ProblemAsync(
                rejected, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
            Assert.True(problem.GetProperty("errors").TryGetProperty("assigneeMemberId", out _));
        }

        using var afterwards = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        Assert.Empty((await JsonOfAsync(afterwards, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
    }

    internal static object CompleteScope(Guid roleId) => new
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
                        estimates = new object[] { new { roleId, hours = 8m } },
                    },
                },
            },
        },
        items = Array.Empty<object>(),
        assumptions = string.Empty,
        exclusions = string.Empty,
    };

    // CA-5: sin el módulo de tareas la cotización funciona igual y las rutas de tareas lo dicen.
    [Fact]
    public async Task WithSupportOffTheQuotationWorksAndTasksAreUnavailable()
    {
        var setup = await SetUpAsync(supportOn: false);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";

        using var detail = await SendAsync(
            setup.Manager, HttpMethod.Get, url, evidence: "projects_quotation_detail_tasks_unavailable.json");
        Assert.False((await JsonOfAsync(detail, HttpStatusCode.OK)).GetProperty("tasksAvailable").GetBoolean());

        // El alcance y las etapas siguen: guardar, pasar a precio y devolver a estimación.
        using var saved = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{url}/scope", CompleteScope(setup.Development), ifMatch: "1");
        await JsonOfAsync(saved, HttpStatusCode.OK);
        using var submitted = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/submit-scope", ifMatch: "2");
        await JsonOfAsync(submitted, HttpStatusCode.OK);
        using var returned = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/return-to-estimation", new { note = "Revisa las horas" }, ifMatch: "3");
        await JsonOfAsync(returned, HttpStatusCode.OK);

        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        await ProblemAsync(listed, HttpStatusCode.UnprocessableEntity, "quotation.project.tasks_unavailable");
        using var generated = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{url}/tasks",
            TaskBody(Guid.CreateVersion7(), setup.TomasId),
            "projects_quotation_tasks_unavailable.json");
        await ProblemAsync(generated, HttpStatusCode.UnprocessableEntity, "quotation.project.tasks_unavailable");
    }

    [Fact]
    public async Task TasksNeedADraftAndADateFromToday()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var voided = await NewQuotationAsync(setup);
        var open = await NewQuotationAsync(setup);

        using var voidResponse = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{voided.Id}/void", ifMatch: "1");
        await JsonOfAsync(voidResponse, HttpStatusCode.OK);

        using var onVoided = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{voided.Id}/tasks",
            TaskBody(Guid.CreateVersion7(), setup.TomasId));
        await ProblemAsync(onVoided, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");

        using var yesterday = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{open.Id}/tasks",
            TaskBody(Guid.CreateVersion7(), setup.TomasId, dueOn: Iso(TodayInBogota().AddDays(-1))));
        var problem = await ProblemAsync(yesterday, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("dueOn", out _));

        // Con sólo projects.read la política corta (403), y una empresa ajena también.
        using var reader = CreateClient(
            setup.Factory, setup.TomasUserId.ToString(), setup.TenantId.ToString(), ProjectReaderPermissions);
        using var asReader = await SendAsync(
            reader, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{open.Id}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId));
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        using var foreign = CreateClient(
            setup.Factory, Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString(), ProjectManagerPermissions);
        using var asForeign = await SendAsync(
            foreign, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{open.Id}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId));
        Assert.Equal(HttpStatusCode.Forbidden, asForeign.StatusCode);
        using var listedByReader = await SendAsync(reader, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{open.Id}/tasks");
        await JsonOfAsync(listedByReader, HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnEstimationTaskMakesItsAssigneeTheEstimator()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";

        using var response = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{url}/tasks",
            TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true),
            "projects_quotation_estimation_task_created.json");

        var task = await JsonOfAsync(response, HttpStatusCode.Created);
        var taskId = task.GetProperty("id").GetGuid();
        Assert.True(task.GetProperty("isEstimation").GetBoolean());
        Assert.Equal("Estimar alcance y horas", task.GetProperty("title").GetString());
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var detail = await JsonOfAsync(fetched, HttpStatusCode.OK);
        Assert.Equal(setup.TomasId, detail.GetProperty("estimatorMemberId").GetGuid());
        Assert.Equal("Tomás Rueda", detail.GetProperty("estimatorName").GetString());
        Assert.Equal(taskId, detail.GetProperty("estimationTaskId").GetGuid());
        Assert.Equal(created.Version + 1, detail.GetProperty("version").GetInt64());
        Assert.Contains("quotation.project.estimation_task_assigned", await AuditActionsOfAsync(setup.Factory, created.Id));

        // La tarea sale marcada en la lista.
        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        var row = Assert.Single((await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
        Assert.True(row.GetProperty("isEstimation").GetBoolean());

        // Tomás, con sólo projects.read, ya edita el alcance: es el estimador.
        using var estimator = CreateClient(
            setup.Factory, setup.TomasUserId.ToString(), setup.TenantId.ToString(), ProjectReaderPermissions);
        using var saved = await SendAsync(
            estimator, HttpMethod.Put, $"{url}/scope", CompleteScope(setup.Development), ifMatch: "2");
        await JsonOfAsync(saved, HttpStatusCode.OK);

        // Una segunda tarea de estimación no entra, y nada se crea en Soporte.
        using var second = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{url}/tasks",
            TaskBody(Guid.CreateVersion7(), setup.CamilaId, isEstimation: true));
        var problem = await ProblemAsync(second, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("isEstimation", out _));
        using var afterwards = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        Assert.Single((await JsonOfAsync(afterwards, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
    }

    // D-3: reenviar el mismo POST de la tarea de estimación ya enlazada responde 201 con la misma tarea, también cuando la cotización ya
    // pasó a precio; no radica otra en Soporte ni sube la versión.
    [Fact]
    public async Task RepeatingTheEstimationTaskRequestAnswersTheSameTask()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var body = TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true);
        using var first = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/tasks", body);
        var taskId = (await JsonOfAsync(first, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        using var again = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/tasks", body);
        var repeated = await JsonOfAsync(again, HttpStatusCode.Created);
        Assert.Equal(taskId, repeated.GetProperty("id").GetGuid());
        Assert.True(repeated.GetProperty("isEstimation").GetBoolean());

        using var saved = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{url}/scope", CompleteScope(setup.Development), ifMatch: "2");
        await JsonOfAsync(saved, HttpStatusCode.OK);
        using var submitted = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/submit-scope", ifMatch: "3");
        var priced = await JsonOfAsync(submitted, HttpStatusCode.OK);
        using var afterPricing = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/tasks", body);
        Assert.Equal(taskId, (await JsonOfAsync(afterPricing, HttpStatusCode.Created)).GetProperty("id").GetGuid());

        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        Assert.Single((await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        Assert.Equal(
            priced.GetProperty("version").GetInt64(), (await JsonOfAsync(fetched, HttpStatusCode.OK)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task AnEstimationTaskInPricingIsStageInvalid()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var saved = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{url}/scope", CompleteScope(setup.Development), ifMatch: "1");
        await JsonOfAsync(saved, HttpStatusCode.OK);
        using var submitted = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/submit-scope", ifMatch: "2");
        await JsonOfAsync(submitted, HttpStatusCode.OK);

        using var estimation = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{url}/tasks",
            TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true));
        await ProblemAsync(estimation, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");

        // Una tarea común sí: la cotización sigue en borrador.
        using var common = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId));
        await JsonOfAsync(common, HttpStatusCode.Created);
        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        Assert.Single((await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
    }

    [Fact]
    public async Task WithAnEstimationTaskTheHeaderKeepsTheEstimator()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var task = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true));
        await JsonOfAsync(task, HttpStatusCode.Created);

        object Header(Guid estimatorId) => new
        {
            name = "Portal de pacientes",
            clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
            leadMemberId = setup.LeadId,
            estimatorMemberId = estimatorId,
            promisedOn = "2027-02-01",
        };

        using var changed = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            url,
            Header(setup.CamilaId),
            "projects_quotation_header_estimator_locked.json",
            ifMatch: "2");
        var problem = await ProblemAsync(changed, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("estimatorMemberId", out _));

        using var same = await SendAsync(setup.Manager, HttpMethod.Put, url, Header(setup.TomasId), ifMatch: "2");
        var detail = await JsonOfAsync(same, HttpStatusCode.OK);
        Assert.Equal(setup.TomasId, detail.GetProperty("estimatorMemberId").GetGuid());
    }

    internal static object HeaderBody(Setup setup, Guid estimatorId, string name = "Portal de pacientes") => new
    {
        name,
        clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
        leadMemberId = setup.LeadId,
        estimatorMemberId = estimatorId,
        promisedOn = "2027-02-01",
    };

    // Tarjeta 512 (a): con support apagado el estimador de una cotización con tarea de estimación lo cambia el líder desde la cabecera.
    [Fact]
    public async Task WithSupportOffTheLeadChangesTheEstimatorOfAQuotationWithAnEstimationTask()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var task = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true));
        await JsonOfAsync(task, HttpStatusCode.Created);
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);

        using var detail = await SendAsync(
            setup.Manager, HttpMethod.Get, url, evidence: "projects_quotation_detail_support_off_hides_estimation_task.json");
        var hidden = await JsonOfAsync(detail, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, hidden.GetProperty("estimationTaskId").ValueKind);
        Assert.Equal(setup.TomasId, hidden.GetProperty("estimatorMemberId").GetGuid());

        using var invalid = await SendAsync(
            setup.Manager, HttpMethod.Put, url, HeaderBody(setup, Guid.CreateVersion7()), ifMatch: "2");
        await ProblemAsync(invalid, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
        using var stale = await SendAsync(
            setup.Manager, HttpMethod.Put, url, HeaderBody(setup, setup.CamilaId), ifMatch: "1");
        await ProblemAsync(stale, HttpStatusCode.PreconditionFailed, "concurrency.conflict");

        using var changed = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            url,
            HeaderBody(setup, setup.CamilaId),
            "projects_quotation_header_estimator_changed_support_off.json",
            ifMatch: "2");
        var after = await JsonOfAsync(changed, HttpStatusCode.OK);
        Assert.Equal(setup.CamilaId, after.GetProperty("estimatorMemberId").GetGuid());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("estimationTaskId").ValueKind);
        Assert.Equal(3, after.GetProperty("version").GetInt64());

        // Camila, con sólo projects.read, edita el alcance; Tomás ya no.
        using var current = CreateClient(
            setup.Factory, setup.CamilaUserId.ToString(), setup.TenantId.ToString(), ProjectReaderPermissions);
        using var saved = await SendAsync(
            current, HttpMethod.Put, $"{url}/scope", CompleteScope(setup.Development), ifMatch: "3");
        await JsonOfAsync(saved, HttpStatusCode.OK);
        using var former = CreateClient(
            setup.Factory, setup.TomasUserId.ToString(), setup.TenantId.ToString(), ProjectReaderPermissions);
        using var forbidden = await SendAsync(
            former,
            HttpMethod.Put,
            $"{url}/scope",
            CompleteScope(setup.Development),
            "projects_quotation_scope_former_estimator_support_off_forbidden.json",
            ifMatch: "4");
        await ProblemAsync(forbidden, HttpStatusCode.Forbidden, "authorization.denied");
    }

    // Tarjeta 513: la tarea que 512 desenlazó se vuelve a enlazar si se reenvía el POST con el clientRequestId original (D-2), y su
    // responsable es el estimador de ahora.
    [Fact]
    public async Task ResendingTheEstimationRequestAfterTheUnlinkRelinksTheTaskWithItsCurrentAssignee()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var body = TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true);
        using var first = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/tasks", body);
        var taskId = (await JsonOfAsync(first, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);

        using var changed = await SendAsync(
            setup.Manager, HttpMethod.Put, url, HeaderBody(setup, setup.CamilaId), ifMatch: "2");
        var unlinked = await JsonOfAsync(changed, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, unlinked.GetProperty("estimationTaskId").ValueKind);
        await EnableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);

        using var again = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/tasks", body);
        var repeated = await JsonOfAsync(again, HttpStatusCode.Created);
        Assert.Equal(taskId, repeated.GetProperty("id").GetGuid());
        Assert.True(repeated.GetProperty("isEstimation").GetBoolean());
        Assert.Equal(setup.TomasId, repeated.GetProperty("assigneeMemberId").GetGuid());

        // El estimador de la cabecera (Camila) cede ante el responsable que la tarea sigue teniendo (Tomás).
        using var detail = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var relinked = await JsonOfAsync(detail, HttpStatusCode.OK);
        Assert.Equal(taskId, relinked.GetProperty("estimationTaskId").GetGuid());
        Assert.Equal(setup.TomasId, relinked.GetProperty("estimatorMemberId").GetGuid());
        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        var row = Assert.Single((await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
        Assert.Equal(setup.TomasId, row.GetProperty("assigneeMemberId").GetGuid());
    }

    // Tarjeta 512 (c): si el estimador no cambió, volver a prender support deja el candado como estaba.
    [Fact]
    public async Task TurningSupportBackOnWithoutChangingTheEstimatorRestoresTheLock()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var task = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true));
        var taskId = (await JsonOfAsync(task, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);

        using var renamed = await SendAsync(
            setup.Manager, HttpMethod.Put, url, HeaderBody(setup, setup.TomasId, "Portal nuevo"), ifMatch: "2");
        var off = await JsonOfAsync(renamed, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, off.GetProperty("estimationTaskId").ValueKind);

        await EnableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);

        using var detail = await SendAsync(
            setup.Manager, HttpMethod.Get, url, evidence: "projects_quotation_detail_support_back_on_linked.json");
        Assert.Equal(taskId, (await JsonOfAsync(detail, HttpStatusCode.OK)).GetProperty("estimationTaskId").GetGuid());
        using var locked = await SendAsync(
            setup.Manager, HttpMethod.Put, url, HeaderBody(setup, setup.CamilaId, "Portal nuevo"), ifMatch: "3");
        var problem = await ProblemAsync(locked, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("estimatorMemberId", out _));
    }

    // CA-2, lectura: el estado de la tarea de estimación en la cotización es el de Soporte, traducido. El movimiento automático lo
    // cubren los eventos de la cotización (productor) y los de Soporte (consumidor); acá se mueve a mano, como lo haría el responsable.
    [Fact]
    public async Task TheEstimationTaskStateFollowsTheQuotation()
    {
        var setup = await SetUpAsync();
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var task = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true));
        var taskId = (await JsonOfAsync(task, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var ticketUrl = $"/api/v1/tenants/{setup.TenantId}/support/tickets/{taskId}";

        async Task<JsonElement> MoveToAsync(string status)
        {
            using var current = await SendAsync(setup.SupportReader, HttpMethod.Get, ticketUrl);
            var version = (await JsonOfAsync(current, HttpStatusCode.OK)).GetProperty("version").GetInt64();
            using var moved = await SendAsync(
                setup.SupportReader,
                HttpMethod.Put,
                $"{ticketUrl}/status",
                new { status },
                ifMatch: version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return await JsonOfAsync(moved, HttpStatusCode.OK);
        }

        async Task<JsonElement> RowAsync(string? evidence = null)
        {
            using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks", evidence: evidence);
            return Assert.Single((await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray()).Clone();
        }

        Assert.Equal("Pending", (await RowAsync()).GetProperty("state").GetString());

        await MoveToAsync("Open");
        var inProgress = await RowAsync();
        Assert.Equal("InProgress", inProgress.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, inProgress.GetProperty("doneAt").ValueKind);

        await MoveToAsync("Resolved");
        var resolved = await RowAsync("projects_quotation_tasks_estimation_done.json");
        Assert.Equal("Done", resolved.GetProperty("state").GetString());
        Assert.True(resolved.GetProperty("isEstimation").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, resolved.GetProperty("doneAt").ValueKind);

        await MoveToAsync("Closed");
        var closed = await RowAsync();
        Assert.Equal("Done", closed.GetProperty("state").GetString());
        Assert.NotEqual(JsonValueKind.Null, closed.GetProperty("doneAt").ValueKind);
    }
}
