using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 645), pasos 5 y 7: leer y guardar el equipo de un proyecto. Los puertos son dobles; los esperados son
/// literales de la siembra, no se calculan con el código bajo prueba.</summary>
public sealed class ProjectTeamHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000ff");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly Guid Ada = Guid.Parse("01900000-0000-7000-8000-0000000000f5");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 22);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectRoleRepository _roles = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    public ProjectTeamHandlerTests()
    {
        _members.Names[Walter] = "Walter Trabajador";
        _members.Names[Lina] = "Lina Líder";
        _members.Names[Ada] = "Ada Asesora";
        _roles.Stored.Add(ProjectRole.Create(Tenant, Developer, "Desarrollo", 120_000m, false, 1, Now));
        _roles.Stored.Add(ProjectRole.Create(Tenant, Designer, "Diseño", 80_000m, false, 2, Now));
    }

    private ProjectTeamComposer Composer(FakeExecutionContext context) => new(
        context, new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP")), _roles, _entries, _members);

    private GetProjectTeamHandler Handler(Guid tenant, FakeTenantModules? modules = null, params string[] permissions)
    {
        var context = new FakeExecutionContext(tenant, permissions);
        return new GetProjectTeamHandler(context, modules ?? new FakeTenantModules(), _projects, _settings, Composer(context));
    }

    /// <summary>Un proyecto nacido de una cotización con una historia, cuyo plan congela el rol de desarrollo a 95 000.</summary>
    private Project QuotedProject()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "COP", false, [], null, [new ProjectsQuotedRate(Developer, 95_000m)]);
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true,
                    [
                        new QuotedItem(Guid.CreateVersion7(), "Talleres con el cliente", null, null, [new QuotedEstimate(Developer, 8m)]),
                    ]),
                ],
                [],
                string.Empty,
                string.Empty),
            Responsible,
            Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private Project BlankProject()
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);
        _projects.Add(project);
        return project;
    }

    private void LogTime(Project project, Guid memberId) =>
        _entries.Stored.Add(project.LogTime(
            project.Stories[0].Id, memberId, new TimeEntryValues(new DateOnly(2026, 12, 21), 90, "Taller"), Today, Now));

    private ProjectBillingSettings StoredTeam(Project project, params (Guid Member, Guid Role)[] team)
    {
        var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
        settings.ReplaceTeam(team.Select(row => new ProjectTeamAssignment(row.Member, row.Role)).ToList(), Now);
        _settings.Stored.Add(settings);
        return settings;
    }

    private Task<ProjectTeamDto> ReadAsync(Project project, params string[] permissions) =>
        Handler(Tenant, permissions: permissions).HandleAsync(new GetProjectTeamQuery(Tenant, project.Id), CancellationToken.None);

    [Fact]
    public async Task ReadingShowsRoleRateAndSource()
    {
        var project = QuotedProject();
        StoredTeam(project, (Lina, Developer), (Walter, Designer));

        var team = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        Assert.Equal(1, team.Version);
        var lina = Assert.Single(team.Members, member => member.MemberId == Lina);
        Assert.Equal("Lina Líder", lina.Name);
        Assert.Equal(Developer, lina.RoleId);
        Assert.Equal("Desarrollo", lina.RoleName);
        Assert.Equal(95_000m, lina.HourlyRate);
        Assert.Equal("Quoted", lina.RateSource);
        var walter = Assert.Single(team.Members, member => member.MemberId == Walter);
        Assert.Equal(Designer, walter.RoleId);
        Assert.Equal("Diseño", walter.RoleName);
        Assert.Equal(80_000m, walter.HourlyRate);
        Assert.Equal("Settings", walter.RateSource);
    }

    [Fact]
    public async Task ABlankProjectUsesTheSettingsRates()
    {
        var project = BlankProject();
        StoredTeam(project, (Lina, Developer));

        var team = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        var lina = Assert.Single(team.Members);
        Assert.Equal(120_000m, lina.HourlyRate);
        Assert.Equal("Settings", lina.RateSource);
    }

    [Fact]
    public async Task WhoLoggedTimeAppearsWithoutRole()
    {
        var project = QuotedProject();
        LogTime(project, Walter);

        var team = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        var walter = Assert.Single(team.Members);
        Assert.Equal(Walter, walter.MemberId);
        Assert.Equal("Walter Trabajador", walter.Name);
        Assert.Null(walter.RoleId);
        Assert.Null(walter.RoleName);
        Assert.Null(walter.HourlyRate);
        Assert.Null(walter.RateSource);
    }

    [Fact]
    public async Task WhoHasRoleAndTimeAppearsOnce()
    {
        var project = QuotedProject();
        StoredTeam(project, (Lina, Developer));
        LogTime(project, Lina);
        LogTime(project, Lina);

        var team = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        var lina = Assert.Single(team.Members);
        Assert.Equal(Developer, lina.RoleId);
    }

    [Fact]
    public async Task WithoutBillingPermissionNoRateTravels()
    {
        var project = QuotedProject();
        StoredTeam(project, (Lina, Developer), (Walter, Designer));
        LogTime(project, Ada);

        var team = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Manage);

        Assert.Equal(3, team.Members.Count);
        Assert.All(team.Members, member => Assert.Null(member.HourlyRate));
        Assert.Equal("Quoted", Assert.Single(team.Members, member => member.MemberId == Lina).RateSource);
        Assert.Equal("Settings", Assert.Single(team.Members, member => member.MemberId == Walter).RateSource);
        Assert.Null(Assert.Single(team.Members, member => member.MemberId == Ada).RateSource);
    }

    [Fact]
    public async Task TheListIsOrderedByNameAndThenId()
    {
        var project = QuotedProject();
        var pedroLow = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
        var pedroHigh = Guid.Parse("01900000-0000-7000-8000-0000000000c2");
        var carlos = Guid.Parse("01900000-0000-7000-8000-0000000000c3");
        var nameless = Guid.Parse("01900000-0000-7000-8000-0000000000c4");
        _members.Names[pedroLow] = "Pedro Pérez";
        _members.Names[pedroHigh] = "Pedro Pérez";
        _members.Names[carlos] = "carlos Castro";
        StoredTeam(
            project,
            (Walter, Developer), (nameless, Developer), (pedroHigh, Developer), (Lina, Developer), (pedroLow, Developer), (carlos, Developer), (Ada, Developer));

        var team = await ReadAsync(project, ProjectsPermissions.Read);

        Assert.Equal([Ada, carlos, Lina, pedroLow, pedroHigh, nameless, Walter], team.Members.Select(member => member.MemberId));
        Assert.Equal("Sin nombre", team.Members.Single(member => member.MemberId == nameless).Name);
    }

    [Fact]
    public async Task WithoutSettingsTheVersionIsZero()
    {
        var project = QuotedProject();

        var team = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        Assert.Empty(team.Members);
        Assert.Equal(0, team.Version);
    }

    [Fact]
    public async Task ReadingWithoutPermissionIsDenied()
    {
        var project = QuotedProject();
        var query = new GetProjectTeamQuery(Tenant, project.Id);

        var withoutRead = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(Tenant, permissions: [ProjectsPermissions.BillingManage]).HandleAsync(query, CancellationToken.None));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(OtherTenant, permissions: [ProjectsPermissions.Read]).HandleAsync(query, CancellationToken.None));
        var moduleOff = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(Tenant, new FakeTenantModules([]), ProjectsPermissions.Read).HandleAsync(query, CancellationToken.None));

        Assert.Equal("authorization.denied", withoutRead.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Equal("tenancy.module_not_enabled", moduleOff.Code);
    }

    [Fact]
    public async Task AnUnknownProjectIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler(Tenant, permissions: [ProjectsPermissions.Read])
                .HandleAsync(new GetProjectTeamQuery(Tenant, Guid.CreateVersion7()), CancellationToken.None));

        Assert.Equal("projects.project.not_found", error.Code);
    }
}
