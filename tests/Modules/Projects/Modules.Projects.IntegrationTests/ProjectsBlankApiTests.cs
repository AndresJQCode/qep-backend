using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19 (proyecto en blanco), pasos 4 a 6: <c>POST /projects</c> y un proyecto en blanco en las lecturas. Los esperados
/// son los literales del seed de <see cref="ProjectsQuotationSeed"/> («Mantenimiento del portal», «Verde Esencial S.A.S.», «Walter
/// Trabajador»), no lo que calcula el código.</summary>
public sealed class ProjectsBlankApiTests
{
    private const string BlankName = "Mantenimiento del portal";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Los cuatro miembros del seed y el cliente «Verde Esencial S.A.S.» creado por la API de clientes con el cliente de Lina.</summary>
    private sealed record Seeded(Members Members, Guid CustomerId, HttpClient Lead) : IDisposable
    {
        public void Dispose() => Lead.Dispose();

        public static async Task<Seeded> OpenAsync(QepApiFactory factory)
        {
            var members = await SeedMembersAsync(factory);
            var lead = CreateLeadClient(factory, members);
            return new Seeded(members, await CreateCustomerAsync(lead), lead);
        }
    }

    private static async Task<int> ProjectCountAsync(HttpClient manager)
    {
        using var list = await SendAsync(manager, HttpMethod.Get, ProjectsUrl());
        return (await JsonOfAsync(list, HttpStatusCode.OK)).GetProperty("items").GetArrayLength();
    }

    [Fact]
    public async Task CreatingABlankProjectReturnsItActiveWithoutEpicsNorStories()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manager = CreateManager(factory);

        using var response = await CreateBlankProjectAsync(
            manager,
            new { name = BlankName, customerId = seeded.CustomerId, responsibleMemberId = seeded.Members.Worker.MembershipId },
            "projects_create_blank.json");

        var board = await JsonOfAsync(response, HttpStatusCode.Created);
        var id = board.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/tenants/{TenantId}/projects/{id}", response.Headers.Location!.ToString());
        Assert.Equal(BlankName, board.GetProperty("name").GetString());
        Assert.Equal("Active", board.GetProperty("status").GetString());
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Equal(seeded.CustomerId, board.GetProperty("customerId").GetGuid());
        Assert.Equal("Verde Esencial S.A.S.", board.GetProperty("customerName").GetString());
        Assert.Equal(JsonValueKind.Null, board.GetProperty("quotationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, board.GetProperty("quotationNumber").ValueKind);
        Assert.Equal(seeded.Members.Worker.MembershipId, board.GetProperty("responsibleMemberId").GetGuid());
        Assert.Equal("Walter Trabajador", board.GetProperty("responsibleName").GetString());
        Assert.Equal(0, board.GetProperty("epics").GetArrayLength());
        Assert.Equal(0, board.GetProperty("stories").GetArrayLength());
        Assert.Equal(0, board.GetProperty("outOfScopeCount").GetInt32());
        Assert.Equal(0, board.GetProperty("storiesDone").GetInt32());
        Assert.Equal(0, board.GetProperty("storiesTotal").GetInt32());
        Assert.Equal(
            ["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"],
            board.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));

        using var read = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}");
        var again = await JsonOfAsync(read, HttpStatusCode.OK);
        Assert.Equal(board.GetRawText(), again.GetRawText());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.created", id.ToString()));
    }

    [Fact]
    public async Task TheNameIsValidated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manager = CreateManager(factory);
        var worker = seeded.Members.Worker.MembershipId;

        using var empty = await CreateBlankProjectAsync(
            manager, new { name = "", customerId = seeded.CustomerId, responsibleMemberId = worker },
            "projects_create_blank_name_required.json");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        var (code, errors) = await ProblemOfAsync(empty);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["name"], errors.Keys);

        using var tooLong = await CreateBlankProjectAsync(
            manager, new { name = new string('a', 201), customerId = seeded.CustomerId, responsibleMemberId = worker });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal(["name"], (await ProblemOfAsync(tooLong)).Errors.Keys);

        Assert.Equal(0, await ProjectCountAsync(manager));
    }

    [Fact]
    public async Task WithoutProjectsManageCreatingIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manager = CreateManager(factory);
        var body = new { name = BlankName, customerId = seeded.CustomerId, responsibleMemberId = seeded.Members.Worker.MembershipId };

        using var reader = CreateReader(factory);
        using var asReader = await CreateBlankProjectAsync(reader, body);
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);

        using var worker = CreateWorkerClient(factory, seeded.Members.Worker);
        using var asWorker = await CreateBlankProjectAsync(worker, body, "projects_create_blank_forbidden.json");
        Assert.Equal(HttpStatusCode.Forbidden, asWorker.StatusCode);

        using var otherTenant = await CreateBlankProjectAsync(manager, body, tenantId: OtherTenantId);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);

        Assert.Equal(0, await ProjectCountAsync(manager));
    }

    // Spec 2026-12-21 (587), D-2 (CA-3): el alta en blanco exige sólo projects.manage. Quien no puede leer clientes crea el proyecto y ve el
    // nombre del cliente de su tenant; exigir además el permiso de Clientes es una decisión que hoy está tomada en contra.
    [Fact]
    public async Task CreatingABlankProjectDoesNotNeedToReadCustomers()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manageOnly = CreateClient(factory, SubjectId, TenantId, Modules.Projects.Application.ProjectsPermissions.Manage);

        using var response = await CreateBlankProjectAsync(
            manageOnly,
            new { name = BlankName, customerId = seeded.CustomerId, responsibleMemberId = seeded.Members.Worker.MembershipId },
            "projects_create_blank_without_customer_read.json");

        var board = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal("Verde Esencial S.A.S.", board.GetProperty("customerName").GetString());
    }

    [Fact]
    public async Task WithoutCustomerItIsCustomerRequired()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manager = CreateManager(factory);
        var worker = seeded.Members.Worker.MembershipId;

        using var missing = await CreateBlankProjectAsync(
            manager, new { name = BlankName, responsibleMemberId = worker }, "projects_create_blank_customer_required.json");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        var (code, errors) = await ProblemOfAsync(missing);
        Assert.Equal("projects.project.customer_required", code);
        Assert.Equal(["customerId"], errors.Keys);

        using var empty = await CreateBlankProjectAsync(
            manager, new { name = BlankName, customerId = Guid.Empty, responsibleMemberId = worker });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        var (emptyCode, emptyErrors) = await ProblemOfAsync(empty);
        Assert.Equal("projects.project.customer_required", emptyCode);
        Assert.Equal(["customerId"], emptyErrors.Keys);

        Assert.Equal(0, await ProjectCountAsync(manager));
    }

    [Fact]
    public async Task ACustomerOfAnotherTenantOrInactiveIsCustomerNotFound()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manager = CreateManager(factory);
        var worker = seeded.Members.Worker.MembershipId;
        await SeedTenantAsync(factory, OtherTenantId);
        var otherTenantCustomer = await SeedCustomerAsync(factory, Guid.Parse(OtherTenantId), "Cliente de otra empresa");

        using var otherTenant = await CreateBlankProjectAsync(
            manager, new { name = BlankName, customerId = otherTenantCustomer, responsibleMemberId = worker },
            "projects_create_blank_customer_other_tenant.json");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, otherTenant.StatusCode);
        var (otherCode, otherErrors) = await ProblemOfAsync(otherTenant);
        Assert.Equal("projects.project.customer_not_found", otherCode);
        Assert.Equal(["customerId"], otherErrors.Keys);

        using var deactivated = await SendAsync(
            seeded.Lead, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/customers/{seeded.CustomerId}/deactivate");
        Assert.True(deactivated.IsSuccessStatusCode, await BodyAsync(deactivated));
        using var inactive = await CreateBlankProjectAsync(
            manager, new { name = BlankName, customerId = seeded.CustomerId, responsibleMemberId = worker },
            "projects_create_blank_customer_inactive.json");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inactive.StatusCode);
        var (inactiveCode, inactiveErrors) = await ProblemOfAsync(inactive);
        Assert.Equal("projects.project.customer_not_found", inactiveCode);
        Assert.Equal(["customerId"], inactiveErrors.Keys);

        using var invented = await CreateBlankProjectAsync(
            manager, new { name = BlankName, customerId = Guid.CreateVersion7(), responsibleMemberId = worker });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invented.StatusCode);
        Assert.Equal("projects.project.customer_not_found", (await ProblemOfAsync(invented)).Code);

        Assert.Equal(0, await ProjectCountAsync(manager));
    }

    [Fact]
    public async Task AResponsibleWithoutWorkNorManageIsNotEligible()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manager = CreateManager(factory);

        using var advisor = await CreateBlankProjectAsync(
            manager,
            new { name = BlankName, customerId = seeded.CustomerId, responsibleMemberId = seeded.Members.Advisor.MembershipId },
            "projects_create_blank_responsible_not_eligible.json");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, advisor.StatusCode);
        var (code, errors) = await ProblemOfAsync(advisor);
        Assert.Equal("projects.project.responsible_not_eligible", code);
        Assert.Equal(["responsibleMemberId"], errors.Keys);

        using var suspended = await CreateBlankProjectAsync(
            manager,
            new { name = BlankName, customerId = seeded.CustomerId, responsibleMemberId = seeded.Members.Suspended.MembershipId });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, suspended.StatusCode);
        Assert.Equal("projects.project.responsible_not_eligible", (await ProblemOfAsync(suspended)).Code);

        Assert.Equal(0, await ProjectCountAsync(manager));
    }

    private static string[] ActionsOf(JsonElement board) =>
        board.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!).ToArray();

    [Fact]
    public async Task TheBlankProjectIsListedWithoutQuotation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await CreateBlankProjectAsync(
            manager,
            new { name = BlankName, customerId = setup.CustomerId, responsibleMemberId = setup.Members.Worker.MembershipId });
        await JsonOfAsync(created, HttpStatusCode.Created);

        using var list = await SendAsync(manager, HttpMethod.Get, ProjectsUrl(), evidenceFile: "projects_list_with_blank.json");

        var body = await JsonOfAsync(list, HttpStatusCode.OK);
        var row = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(BlankName, row.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("quotationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("quotationNumber").ValueKind);
        Assert.Equal("Verde Esencial S.A.S.", row.GetProperty("customerName").GetString());
        Assert.Equal("Walter Trabajador", row.GetProperty("responsibleName").GetString());
        Assert.Equal("Active", row.GetProperty("status").GetString());
        Assert.Equal(0, row.GetProperty("storiesDone").GetInt32());
        Assert.Equal(0, row.GetProperty("storiesTotal").GetInt32());
        Assert.Equal(0, row.GetProperty("epicsTotal").GetInt32());
        var pending = Assert.Single(body.GetProperty("quotationsWithoutProject").EnumerateArray());
        Assert.Equal("Portal de pacientes", pending.GetProperty("name").GetString());

        foreach (var term in new[] { "esencial", "mantenimiento" })
        {
            using var search = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}?q={term}");
            var found = Assert.Single((await JsonOfAsync(search, HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
            Assert.Equal(BlankName, found.GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task TheBlankBoardHasNoQuotationNorQuotedScopeAction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        await SeedRoleAndServiceTypeAsync(factory);
        // Un cliente con los tres permisos: así «MoveStory» y «EditStory» (projects.work) también salen en las dos listas.
        using var all = CreateClient(
            factory, SubjectId, TenantId, Modules.Projects.Application.ProjectsPermissions.Read,
            Modules.Projects.Application.ProjectsPermissions.Work, Modules.Projects.Application.ProjectsPermissions.Manage);
        using var created = await CreateBlankProjectAsync(
            all,
            new { name = BlankName, customerId = setup.CustomerId, responsibleMemberId = setup.Members.Worker.MembershipId });
        var blankId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var fromQuotation = await SendAsync(
            all,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var quotationBoard = await JsonOfAsync(fromQuotation, HttpStatusCode.Created);

        using var read = await SendAsync(all, HttpMethod.Get, $"{ProjectsUrl()}/{blankId}", evidenceFile: "projects_board_blank.json");

        var board = await JsonOfAsync(read, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, board.GetProperty("quotationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, board.GetProperty("quotationNumber").ValueKind);
        Assert.Equal(["MoveStory", "EditStory", "LogTime", "CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"], ActionsOf(board));
        Assert.Equal(ActionsOf(quotationBoard), ActionsOf(board));

        using var scope = await SendAsync(
            all, HttpMethod.Get, $"{ProjectsUrl()}/{blankId}/quoted-scope", evidenceFile: "projects_blank_quoted_scope_not_found.json");
        Assert.Equal(HttpStatusCode.NotFound, scope.StatusCode);
        Assert.Equal("projects.project.no_quoted_scope", (await ProblemOfAsync(scope)).Code);
    }

    [Fact]
    public async Task ANewStoryInABlankProjectCreatedByTheRouteKeepsItsServiceTypeWithoutTheMark()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var seeded = await Seeded.OpenAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await CreateBlankProjectAsync(
            manager,
            new { name = BlankName, customerId = seeded.CustomerId, responsibleMemberId = seeded.Members.Worker.MembershipId });
        var blankId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var serviceType = await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        using var lina = CreateManagerMemberClient(factory, seeded.Members.Lead);

        using var response = await SendAsync(
            lina,
            HttpMethod.Post,
            $"{ProjectsUrl()}/{blankId}/stories",
            new { title = "Ajustar el formulario de citas", serviceTypeId = serviceType },
            ifMatch: "\"1\"");

        var story = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal("HU-1", story.GetProperty("key").GetString());
        Assert.False(story.GetProperty("outOfScope").GetBoolean());
        Assert.Equal(serviceType, story.GetProperty("serviceTypeId").GetGuid());
    }
}
