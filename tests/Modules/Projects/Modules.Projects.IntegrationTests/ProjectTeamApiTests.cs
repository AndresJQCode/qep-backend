using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-22 (tarjeta 645), paso 9: <c>GET</c> y <c>PUT /projects/{id}/team</c> contra Postgres. Los esperados son literales de
/// la siembra: el rol «Desarrollo» vale 120 000 en la configuración y 95 000 congelado en la cotización. Cada prueba que deja evidencia lo
/// hace con datos de seed, nunca reales.</summary>
public sealed class ProjectTeamApiTests
{
    private const decimal QuotedRate = 95_000m;

    private static string TeamUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/team";

    /// <summary>Quien lee y guarda el equipo con tarifas: <c>projects.read</c> y <c>projects.billing.manage</c>.</summary>
    private static HttpClient CreateTeamClient(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

    private static Task<HttpResponseMessage> PutTeamAsync(
        HttpClient client, Guid projectId, long version, object[] members, string? evidenceFile = null, string tenantId = TenantId) =>
        SendAsync(client, HttpMethod.Put, TeamUrl(projectId, tenantId), new { members }, evidenceFile, $"\"{version}\"");

    private static object Row(Guid memberId, Guid? roleId) => new { memberId, roleId };

    /// <summary>El proyecto de la cotización sembrada, con «Desarrollo» congelado a <see cref="QuotedRate"/>, y el rol de la configuración a
    /// 120 000. Trae las claves HU-n para registrar tiempo.</summary>
    private static async Task<OpenedBoard> OpenQuotedAsync(QepApiFactory factory)
    {
        var setup = await SetUpApprovedWithBillingAsync(
            factory, ProjectBillingMode.Fixed, rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", QuotedRate)]);
        var developmentType = await SeedRoleAndServiceTypeAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await OpenedBoard.JsonOfAsync(created, HttpStatusCode.Created);
        return new OpenedBoard(
            setup,
            board.GetProperty("id").GetGuid(),
            developmentType,
            board.GetProperty("stories").EnumerateArray().ToDictionary(story => story.GetProperty("key").GetString()!, story => story.GetProperty("id").GetGuid()),
            board.GetProperty("epics").EnumerateArray().ToDictionary(epic => epic.GetProperty("name").GetString()!, epic => epic.GetProperty("id").GetGuid()));
    }

    private static async Task SetSettingsRateAsync(QepApiFactory factory, decimal rate)
    {
        using var catalog = CreateCatalogManager(factory);
        using var response = await SendAsync(catalog, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[] { new { id = DevelopmentRole, name = "Desarrollo", hourlyRate = rate, archived = false } },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task LogTimeByWalterAsync(QepApiFactory factory, OpenedBoard opened)
    {
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var logged = await LogTimeAsync(walter, opened, "HU-1", new { date = "2026-12-19", minutes = 90, note = "Taller con el cliente" });
        Assert.Equal(HttpStatusCode.Created, logged.StatusCode);
    }

// Un COP y un USD distintos por rol (120000 y 35, 80000 y 28): si se confunde la moneda, la cifra no coincide. «Soporte» sólo tiene pesos.
    private static readonly Guid DesignRole = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly Guid SupportRole = Guid.Parse("01900000-0000-7000-8000-000000000a03");

    private static async Task PutRolesWithDollarRatesAsync(QepApiFactory factory)
    {
        using var manager = CreateManager(factory);
        using var response = await SendAsync(manager, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[]
            {
                new { id = DevelopmentRole, name = "Desarrollo", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 120_000m }, new { currency = "USD", hourlyRate = 35m } } },
                new { id = DesignRole, name = "Diseño", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 80_000m }, new { currency = "USD", hourlyRate = 28m } } },
                new { id = SupportRole, name = "Soporte", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 60_000m } } },
            },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static JsonElement MemberOf(JsonElement team, Guid memberId) =>
        team.GetProperty("members").EnumerateArray().Single(member => member.GetProperty("memberId").GetGuid() == memberId);

    [Fact]
    public async Task AQuotedRoleKeepsItsRateAfterTheSettingsChange()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        using var client = CreateTeamClient(factory);
        var lina = opened.Setup.Members.Lead.MembershipId;
        using var saved = await PutTeamAsync(client, opened.ProjectId, 0, [Row(lina, DevelopmentRole)]);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // La configuración sube a 150 000: la tarifa congelada en la cotización no se mueve.
        await SetSettingsRateAsync(factory, 150_000m);

        using var response = await SendAsync(
            client, HttpMethod.Get, TeamUrl(opened.ProjectId), evidenceFile: "projects_team_quoted_rate.json");

        var team = await OpenedBoard.JsonOfAsync(response);
        var member = MemberOf(team, lina);
        Assert.Equal("Desarrollo", member.GetProperty("roleName").GetString());
        Assert.Equal(QuotedRate, member.GetProperty("hourlyRate").GetDecimal());
        Assert.Equal("Quoted", member.GetProperty("rateSource").GetString());
        Assert.DoesNotContain("150000", await BodyAsync(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABlankProjectFollowsTheSettingsRate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        await SeedRoleAndServiceTypeAsync(factory);
        using var lead = CreateLeadClient(factory, members);
        var customerId = await CreateCustomerAsync(lead);
        using var manager = CreateManager(factory);
        using var created = await CreateBlankProjectAsync(
            manager, new { name = "Mantenimiento del portal", customerId, responsibleMemberId = members.Worker.MembershipId });
        var projectId = (await OpenedBoard.JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var client = CreateTeamClient(factory);
        using var saved = await PutTeamAsync(client, projectId, 0, [Row(members.Lead.MembershipId, DevelopmentRole)]);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var before = await SendAsync(
            client, HttpMethod.Get, TeamUrl(projectId), evidenceFile: "projects_team_blank_settings_rate.json");

        var member = MemberOf(await OpenedBoard.JsonOfAsync(before), members.Lead.MembershipId);
        Assert.Equal(120_000m, member.GetProperty("hourlyRate").GetDecimal());
        Assert.Equal("Settings", member.GetProperty("rateSource").GetString());

        // Sin tarifa congelada, el cambio de la configuración sí cuenta.
        await SetSettingsRateAsync(factory, 150_000m);
        using var after = await SendAsync(client, HttpMethod.Get, TeamUrl(projectId));
        Assert.Equal(
            150_000m, MemberOf(await OpenedBoard.JsonOfAsync(after), members.Lead.MembershipId).GetProperty("hourlyRate").GetDecimal());
    }

    [Fact]
    public async Task WhoLoggedTimeAppearsWithoutRole()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await LogTimeByWalterAsync(factory, opened);
        using var client = CreateTeamClient(factory);

        using var response = await SendAsync(
            client, HttpMethod.Get, TeamUrl(opened.ProjectId), evidenceFile: "projects_team_member_without_role.json");

        var team = await OpenedBoard.JsonOfAsync(response);
        var walter = Assert.Single(team.GetProperty("members").EnumerateArray());
        Assert.Equal(opened.Setup.Members.Worker.MembershipId, walter.GetProperty("memberId").GetGuid());
        Assert.Equal("Walter Trabajador", walter.GetProperty("name").GetString());
        // Los cuatro campos viajan, en null: la pantalla avisa en vez de esconder a quien trabajó.
        foreach (var field in new[] { "roleId", "roleName", "hourlyRate", "rateSource" })
        {
            Assert.Equal(JsonValueKind.Null, walter.GetProperty(field).ValueKind);
        }

        Assert.Equal(0, team.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task WithoutBillingPermissionNoRateTravels()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var lina = opened.Setup.Members.Lead.MembershipId;
        using var billing = CreateTeamClient(factory);
        using var saved = await PutTeamAsync(billing, opened.ProjectId, 0, [Row(lina, DevelopmentRole)]);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        // Con projects.manage pero sin projects.billing.manage: la tarifa es dinero y no viaja.
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Get, TeamUrl(opened.ProjectId), evidenceFile: "projects_team_without_billing_permission.json");

        var team = await OpenedBoard.JsonOfAsync(response);
        var member = MemberOf(team, lina);
        Assert.Equal(JsonValueKind.Null, member.GetProperty("hourlyRate").ValueKind);
        Assert.Equal("Quoted", member.GetProperty("rateSource").GetString());
        var text = await BodyAsync(response);
        Assert.DoesNotContain("95000", text, StringComparison.Ordinal);
        Assert.DoesNotContain("120000", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SavingTheTeamRaisesTheBillingVersionOnly()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var members = opened.Setup.Members;
        using var client = CreateTeamClient(factory);
        using var manager = CreateManager(factory);
        var boardVersion = (await opened.GetBoardAsync(manager)).GetProperty("version").GetInt64();

        using var response = await PutTeamAsync(
            client, opened.ProjectId, 0,
            [Row(members.Lead.MembershipId, DevelopmentRole), Row(members.Worker.MembershipId, null)],
            "projects_team_saved.json");

        var team = await OpenedBoard.JsonOfAsync(response);
        Assert.Equal(1, team.GetProperty("version").GetInt64());
        // Sin rol no se guarda ni sale: nadie registró tiempo todavía.
        var lina = Assert.Single(team.GetProperty("members").EnumerateArray());
        Assert.Equal(members.Lead.MembershipId, lina.GetProperty("memberId").GetGuid());
        Assert.Equal(QuotedRate, lina.GetProperty("hourlyRate").GetDecimal());
        // La misma versión en el plan de cobro; la del tablero no se movió.
        using var billing = await SendAsync(client, HttpMethod.Get, ProjectBillingApiTests.BillingUrl(opened.ProjectId));
        Assert.Equal(1, (await OpenedBoard.JsonOfAsync(billing)).GetProperty("version").GetInt64());
        Assert.Equal(boardVersion, (await opened.GetBoardAsync(manager)).GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.team.replaced", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task AnotherTenantsRoleIsInvalid()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        var foreignRole = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        using var foreign = await SendAsync(outsider, HttpMethod.Put, $"{ProjectsUrl(OtherTenantId)}/roles", new
        {
            roles = new[] { new { id = foreignRole, name = "Diseño ajeno", hourlyRate = 70_000m, archived = false } },
        });
        Assert.Equal(HttpStatusCode.OK, foreign.StatusCode);
        using var client = CreateTeamClient(factory);

        using var response = await PutTeamAsync(
            client, opened.ProjectId, 0, [Row(opened.Setup.Members.Lead.MembershipId, foreignRole)], "projects_team_role_invalid.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.team.role_invalid", code);
        Assert.Equal(["members[0].roleId"], errors.Keys);
        using var after = await SendAsync(client, HttpMethod.Get, TeamUrl(opened.ProjectId));
        var team = await OpenedBoard.JsonOfAsync(after);
        Assert.Empty(team.GetProperty("members").EnumerateArray());
        Assert.Equal(0, team.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task SomeoneWhoCannotWorkIsNotEligible()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var members = opened.Setup.Members;
        using var client = CreateTeamClient(factory);

        // Ada (asesora, sin permiso de proyectos) y Sara (suspendida) no pueden estar; Lina sí.
        using var response = await PutTeamAsync(
            client, opened.ProjectId, 0,
            [Row(members.Advisor.MembershipId, DevelopmentRole), Row(members.Lead.MembershipId, DevelopmentRole), Row(members.Suspended.MembershipId, DevelopmentRole)],
            "projects_team_member_not_eligible.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.team.member_not_eligible", code);
        Assert.Equal(["members[0].memberId", "members[2].memberId"], errors.Keys.Order());
    }

    [Fact]
    public async Task AStaleVersionIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var members = opened.Setup.Members;
        using var client = CreateTeamClient(factory);
        using var first = await PutTeamAsync(client, opened.ProjectId, 0, [Row(members.Lead.MembershipId, DevelopmentRole)]);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // Quien cargó el equipo antes del primer guardado manda todavía la versión 0.
        using var response = await PutTeamAsync(
            client, opened.ProjectId, 0, [Row(members.Worker.MembershipId, DevelopmentRole)], "projects_team_version_conflict.json");

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(response)).Code);
        using var after = await SendAsync(client, HttpMethod.Get, TeamUrl(opened.ProjectId));
        var team = await OpenedBoard.JsonOfAsync(after);
        Assert.Equal(members.Lead.MembershipId, Assert.Single(team.GetProperty("members").EnumerateArray()).GetProperty("memberId").GetGuid());
    }

    [Fact]
    public async Task WithoutIfMatchIs428()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        using var client = CreateTeamClient(factory);

        using var response = await SendAsync(
            client, HttpMethod.Put, TeamUrl(opened.ProjectId), new { members = Array.Empty<object>() },
            "projects_team_if_match_required.json");

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task AnotherTenantIsForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        // La ruta de esta empresa, con permisos de otra: 403, nunca 404.
        using var read = await SendAsync(
            outsider, HttpMethod.Get, TeamUrl(projectId), evidenceFile: "projects_team_other_tenant_forbidden.json");
        using var write = await PutTeamAsync(outsider, projectId, 0, []);
        // Y el proyecto de esta empresa por la ruta de la suya: no existe, 404.
        using var own = await SendAsync(outsider, HttpMethod.Get, TeamUrl(projectId, OtherTenantId));

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(read)).Code);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, own.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(own)).Code);
    }

    [Fact]
    public async Task TwoFirstSavesAtOnceLeaveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var members = opened.Setup.Members;
        using var first = CreateTeamClient(factory);
        using var second = CreateTeamClient(factory);

        // Las dos cargaron «sin equipo» (versión 0) y guardan a la vez: una gana y la otra recibe 412, nunca un 500.
        var one = PutTeamAsync(first, opened.ProjectId, 0, [Row(members.Lead.MembershipId, DevelopmentRole)]);
        var other = PutTeamAsync(second, opened.ProjectId, 0, [Row(members.Worker.MembershipId, DevelopmentRole)]);
        using var responseOne = await one;
        using var responseOther = await other;

        await AssertRaceStatusesAsync(
            factory, [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], responseOne, responseOther);
    }

    // A-1 y A-2 (tarjeta 713): la cotización está en dólares y la empresa en pesos. Un rol que no se cotizó se muestra con su tarifa en dólares; sin ella
    // no hay cifra, y la de pesos no sale ni por error.
    [Fact]
    public async Task ADollarProjectShowsTheDollarRateOfAnUnquotedRoleAndNothingForARoleWithoutOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await PutRolesWithDollarRatesAsync(factory);
        using var client = CreateTeamClient(factory);
        var lina = opened.Setup.Members.Lead.MembershipId;
        var walter = opened.Setup.Members.Worker.MembershipId;
        using var saved = await PutTeamAsync(client, opened.ProjectId, 0, [Row(lina, DesignRole), Row(walter, SupportRole)]);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var response = await SendAsync(client, HttpMethod.Get, TeamUrl(opened.ProjectId));

        var team = await OpenedBoard.JsonOfAsync(response);
        var designer = MemberOf(team, lina);
        Assert.Equal("Diseño", designer.GetProperty("roleName").GetString());
        Assert.Equal(28m, designer.GetProperty("hourlyRate").GetDecimal());
        Assert.Equal("Settings", designer.GetProperty("rateSource").GetString());
        var support = MemberOf(team, walter);
        Assert.Equal("Soporte", support.GetProperty("roleName").GetString());
        Assert.Equal(JsonValueKind.Null, support.GetProperty("hourlyRate").ValueKind);
        Assert.Equal("Settings", support.GetProperty("rateSource").GetString());
        var body = await BodyAsync(response);
        Assert.DoesNotContain("80000", body, StringComparison.Ordinal);
        Assert.DoesNotContain("60000", body, StringComparison.Ordinal);
    }

    // A-5: lo ya cotizado conserva su tarifa congelada aunque la configuración ahora tenga una en dólares para ese rol.
    [Fact]
    public async Task AQuotedRoleKeepsItsFrozenRateEvenWhenTheSettingsNowHaveADollarRateForIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await PutRolesWithDollarRatesAsync(factory);
        using var client = CreateTeamClient(factory);
        var lina = opened.Setup.Members.Lead.MembershipId;
        using var saved = await PutTeamAsync(client, opened.ProjectId, 0, [Row(lina, DevelopmentRole)]);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var response = await SendAsync(client, HttpMethod.Get, TeamUrl(opened.ProjectId));

        var member = MemberOf(await OpenedBoard.JsonOfAsync(response), lina);
        Assert.Equal(QuotedRate, member.GetProperty("hourlyRate").GetDecimal());
        Assert.Equal("Quoted", member.GetProperty("rateSource").GetString());
    }
}
