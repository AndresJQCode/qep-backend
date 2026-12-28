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
        _roles.Stored.Add(ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 120_000m)), "COP", false, 1, Now));
        _roles.Stored.Add(ProjectRole.Create(Tenant, Designer, "Diseño", RoleRates.Of(("COP", 80_000m)), "COP", false, 2, Now));
    }

    private ProjectTeamComposer Composer(FakeExecutionContext context) => new(
        context, new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository()), _roles, _entries, _members,
        new FakeTenantDefaultCurrency("COP"));

    private GetProjectTeamHandler Handler(Guid tenant, FakeTenantModules? modules = null, params string[] permissions)
    {
        var context = new FakeExecutionContext(tenant, permissions);
        return new GetProjectTeamHandler(context, modules ?? new FakeTenantModules(), _projects, _settings, Composer(context));
    }

    /// <summary>Un proyecto nacido de una cotización con una historia, cuyo plan congela el rol de desarrollo a 95 000.</summary>
    private Project QuotedProject()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "COP", false, [], null, [new ProjectsQuotedRate(Developer, 95_000m)], null, null, 0);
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

    // A-1 y A-2 (tarjeta 713): en un proyecto en dólares la tarifa de un rol que no se cotizó es la de dólares; sin ella no hay cifra, y nunca sale la de pesos.
    [Fact]
    public async Task ADollarProjectShowsTheDollarRateOfAnUnquotedRoleAndNoneForARoleWithoutOne()
    {
        var support = Guid.Parse("01900000-0000-7000-8000-0000000000a3");
        _roles.Stored.Add(ProjectRole.Create(
            Tenant, support, "Soporte", RoleRates.Of(("COP", 60_000m), ("USD", 35m)), "COP", false, 3, Now));
        var project = QuotedProject();
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "USD", false, [], null, [new ProjectsQuotedRate(Developer, 28m)], null, null, 0);
        StoredTeam(project, (Lina, Developer), (Walter, Designer), (Ada, support));

        var team = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        var lina = Assert.Single(team.Members, member => member.MemberId == Lina);
        Assert.Equal((28m, "Quoted"), (lina.HourlyRate, lina.RateSource));
        var walter = Assert.Single(team.Members, member => member.MemberId == Walter);
        Assert.Equal("Diseño", walter.RoleName);
        Assert.Null(walter.HourlyRate);
        Assert.Equal("Settings", walter.RateSource);
        var ada = Assert.Single(team.Members, member => member.MemberId == Ada);
        Assert.Equal((35m, "Settings"), (ada.HourlyRate, ada.RateSource));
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

    // ---- Paso 7: guardar el equipo ----

    private static readonly Guid Sara = Guid.Parse("01900000-0000-7000-8000-0000000000f6");
    private static readonly Guid ArchivedRole = Guid.Parse("01900000-0000-7000-8000-0000000000a3");

    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();

    private ReplaceProjectTeamHandler Saver(Guid tenant, FakeTenantModules? modules = null, params string[] permissions)
    {
        var context = new FakeExecutionContext(tenant, permissions);
        return new ReplaceProjectTeamHandler(
            context,
            modules ?? new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _settings,
            _members,
            Composer(context),
            _unitOfWork,
            _audit,
            new ReplaceProjectTeamValidator());
    }

    private Task<ProjectTeamDto> SaveAsync(
        Project project, long expectedVersion, ProjectTeamMemberRequest?[] members, params string[] permissions) =>
        Saver(Tenant, permissions: permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions)
            .HandleAsync(
                new ReplaceProjectTeamCommand(Tenant, project.Id, expectedVersion, new ReplaceProjectTeamRequest(members)),
                CancellationToken.None);

    private static ProjectTeamMemberRequest Row(Guid member, Guid? role) => new(member, role);

    private void Eligible(params (Guid Id, string Name)[] people)
    {
        foreach (var (id, name) in people)
        {
            _members.Eligible.Add(new ProjectsMember(id, name, null));
        }
    }

    [Fact]
    public async Task SavingReplacesTheTeamAuditsAndReturnsIt()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"), (Walter, "Walter Trabajador"));

        var team = await SaveAsync(project, 0, [Row(Lina, Developer), Row(Walter, Designer)]);

        Assert.Equal(1, team.Version);
        Assert.Equal([Lina, Walter], team.Members.Select(member => member.MemberId));
        Assert.Equal([95_000m, 80_000m], team.Members.Select(member => member.HourlyRate));
        Assert.Equal(["Quoted", "Settings"], team.Members.Select(member => member.RateSource));
        var saved = Assert.Single(_settings.Added);
        Assert.Equal(2, saved.Team.Count);
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.team.replaced", "project", project.Id.ToString(), "success"), entry);
        Assert.Equal(["team"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task SavingTheSameTeamWritesNothing()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"));
        StoredTeam(project, (Lina, Developer));

        var team = await SaveAsync(project, 1, [Row(Lina, Developer)]);

        Assert.Equal(1, team.Version);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnEmptyListWithoutSettingsWritesNothing()
    {
        var project = QuotedProject();

        var team = await SaveAsync(project, 0, []);

        Assert.Empty(team.Members);
        Assert.Equal(0, team.Version);
        Assert.Empty(_settings.Added);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task AStaleVersionIsConflict(bool withSettings, long expected)
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"));
        if (withSettings)
        {
            StoredTeam(project, (Lina, Developer));
        }

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            SaveAsync(project, expected, [Row(Lina, Designer)]));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task TheVersionIsCheckedBeforeThePeople()
    {
        var project = QuotedProject();
        StoredTeam(project, (Lina, Developer));

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            SaveAsync(project, 0, [Row(Guid.CreateVersion7(), Developer)]));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    [Fact]
    public async Task AMemberWhoCannotBeOnTheTeamIsMarked()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"));
        var invented = Guid.CreateVersion7();

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            SaveAsync(project, 0, [Row(Ada, Developer), Row(Lina, Developer), Row(invented, Designer)]));

        Assert.Equal("projects.team.member_not_eligible", error.Code);
        Assert.Equal(["Members[0].MemberId", "Members[2].MemberId"], error.FieldErrors.Keys.Order());
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_settings.Added);
    }

    [Fact]
    public async Task ARowWithABadMemberAndABadRoleIsMarkedAsTheMember()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"));

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            SaveAsync(project, 0, [Row(Lina, Developer), Row(Guid.CreateVersion7(), Guid.CreateVersion7())]));

        Assert.Equal("projects.team.member_not_eligible", error.Code);
        Assert.Equal("Members[1].MemberId", Assert.Single(error.FieldErrors.Keys));
    }

    [Theory]
    [InlineData("team")]
    [InlineData("time")]
    public async Task WhoIsAlreadyOnTheTeamOrLoggedTimeCanStillBeSaved(string why)
    {
        // Sara ya no está activa ni puede trabajar en proyectos: sus horas todavía hay que valorarlas y su rol se puede cambiar.
        var project = QuotedProject();
        if (why == "team")
        {
            StoredTeam(project, (Sara, Developer));
        }
        else
        {
            LogTime(project, Sara);
        }

        var team = await SaveAsync(project, why == "team" ? 1 : 0, [Row(Sara, Designer)]);

        var sara = Assert.Single(team.Members);
        Assert.Equal(Designer, sara.RoleId);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("another tenant")]
    [InlineData("archived and not quoted")]
    public async Task AnInvalidRoleIsMarked(string scenario)
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"), (Walter, "Walter Trabajador"));
        var roleId = Guid.CreateVersion7();
        if (scenario == "another tenant")
        {
            _roles.Stored.Add(ProjectRole.Create(OtherTenant, roleId, "Ajeno", RoleRates.Of(("COP", 10m)), "COP", false, 1, Now));
        }
        else if (scenario == "archived and not quoted")
        {
            roleId = ArchivedRole;
            _roles.Stored.Add(ProjectRole.Create(Tenant, ArchivedRole, "Antiguo", RoleRates.Of(("COP", 50_000m)), "COP", true, 3, Now));
        }

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            SaveAsync(project, 0, [Row(Lina, Developer), Row(Walter, roleId)]));

        Assert.Equal("projects.team.role_invalid", error.Code);
        Assert.Equal("Members[1].RoleId", Assert.Single(error.FieldErrors.Keys));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnArchivedRoleIsAcceptedIfQuotedOrAlreadyHeld()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"), (Walter, "Walter Trabajador"), (Ada, "Ada Asesora"));
        // Desarrollo se archiva después de cotizarse; Antiguo no se cotizó pero Lina ya lo tenía.
        _roles.Stored.RemoveAll(role => role.Id == Developer);
        _roles.Stored.Add(ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 120_000m)), "COP", true, 1, Now));
        _roles.Stored.Add(ProjectRole.Create(Tenant, ArchivedRole, "Antiguo", RoleRates.Of(("COP", 50_000m)), "COP", true, 3, Now));
        StoredTeam(project, (Lina, ArchivedRole));

        var team = await SaveAsync(project, 1, [Row(Lina, ArchivedRole), Row(Walter, Developer)]);

        Assert.Equal(1, team.Members.Count(member => member.RoleId == ArchivedRole));
        Assert.Equal("Quoted", team.Members.Single(member => member.MemberId == Walter).RateSource);

        // El mismo rol archivado, sin cotizar, para otra persona que no lo tenía: no vale.
        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            SaveAsync(project, team.Version, [Row(Lina, ArchivedRole), Row(Ada, ArchivedRole)]));
        Assert.Equal("projects.team.role_invalid", error.Code);
        Assert.Equal("Members[1].RoleId", Assert.Single(error.FieldErrors.Keys));
    }

    [Fact]
    public async Task ANullRoleRemovesTheMemberFromTheTeam()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"), (Walter, "Walter Trabajador"));
        StoredTeam(project, (Lina, Developer), (Walter, Designer));
        LogTime(project, Walter);

        var team = await SaveAsync(project, 1, [Row(Lina, null), Row(Walter, null)]);

        // Lina no tiene tiempo: sale de la lista. Walter registró tiempo: sigue, sin rol.
        var walter = Assert.Single(team.Members);
        Assert.Equal(Walter, walter.MemberId);
        Assert.Null(walter.RoleId);
        Assert.Equal(2, team.Version);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task APausedProjectAcceptsItsTeam()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"));
        project.Pause(null, Now);

        var team = await SaveAsync(project, 0, [Row(Lina, Developer)]);

        Assert.Equal(1, team.Version);
    }

    [Fact]
    public async Task SavingDoesNotTouchTheProjectVersion()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"));
        var before = project.Version;

        await SaveAsync(project, 0, [Row(Lina, Developer)]);

        Assert.Equal(before, project.Version);
    }

    [Fact]
    public async Task SavingNeedsBillingManage()
    {
        var project = QuotedProject();
        Eligible((Lina, "Lina Líder"));
        var command = new ReplaceProjectTeamCommand(
            Tenant, project.Id, 0, new ReplaceProjectTeamRequest([Row(Lina, Developer)]));

        var withoutPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Saver(Tenant, permissions: [ProjectsPermissions.Read, ProjectsPermissions.Manage]).HandleAsync(command, CancellationToken.None));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Saver(OtherTenant, permissions: [ProjectsPermissions.BillingManage]).HandleAsync(command, CancellationToken.None));
        var moduleOff = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Saver(Tenant, new FakeTenantModules([]), ProjectsPermissions.BillingManage).HandleAsync(command, CancellationToken.None));

        Assert.Equal("authorization.denied", withoutPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Equal("tenancy.module_not_enabled", moduleOff.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ABadBodyIsAValidationErrorAndAnUnknownProjectIsNotFound()
    {
        var project = QuotedProject();

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SaveAsync(project, 0, [null]));
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Saver(Tenant, permissions: [ProjectsPermissions.BillingManage]).HandleAsync(
                new ReplaceProjectTeamCommand(Tenant, Guid.CreateVersion7(), 0, new ReplaceProjectTeamRequest([])),
                CancellationToken.None));

        Assert.Equal("projects.project.not_found", error.Code);
    }
}
