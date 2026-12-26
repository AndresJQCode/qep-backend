using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19 (agregar una fase opcional), paso 3: el orden de los errores, la auditoría y el actor nulo del handler, con los
/// puertos como dobles. El tablero que devuelve se compone con el compositor de verdad.</summary>
public sealed class AddProjectOptionalPhaseHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000e3");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000e4");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    private static readonly Guid IntegrationsPhase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectHoursNoticeRepository _notices = new();
    private readonly FakeProjectHoursEventPublisher _events = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "COP", false, [], null, [], null, null, 0),
    };
    private readonly FakeProjectAddedMilestoneRepository _added = new();

    public AddProjectOptionalPhaseHandlerTests() =>
        _plans.OptionalPhases[IntegrationsPhase] = new ProjectsBillingAmounts(1_234_567m, 1_234_567m, 0m, 234_567.73m, null);

    private static QuotedItem Item(string text) =>
        new(Guid.CreateVersion7(), text, null, Guid.CreateVersion7(), [new QuotedEstimate(Developer, 8m)]);

    private Project StoredProject(decimal looseItemHours = 8m)
    {
        var scope = new QuotedScope(
            [
                new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item("Talleres con el cliente"), Item("Mapa de procesos")]),
                new QuotedPhase(MobilePhase, "App móvil", true, true, [Item("App iOS y Android")]),
                new QuotedPhase(IntegrationsPhase, "Integraciones", true, false, [Item("Conector con el ERP")]),
            ],
            [new QuotedItem(Guid.CreateVersion7(), "Capacitación", null, Guid.CreateVersion7(), [new QuotedEstimate(Developer, looseItemHours)])],
            string.Empty,
            string.Empty);
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            scope,
            Lina,
            Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private ProjectHoursWriter Hours() => TestHoursWriter.Create(_unitOfWork, _projects, _entries, _notices, _events);

    private AddProjectOptionalPhaseHandler Handler(Guid? memberId = null, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.Manage] : permissions);
        return new AddProjectOptionalPhaseHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now.AddDays(2)),
            _projects,
            Hours(),
            _audit,
            new ProjectsCaller(new FakeMembershipDirectory(memberId), context),
            TestBoardComposer.Create(context, _members),
            new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), _added),
            _added,
            new AddProjectOptionalPhaseValidator());
    }

    private void AssertNothingHappened()
    {
        Assert.Empty(_audit.Entries);
        Assert.Empty(_added.Stored);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AddingTheOptionalPhaseSavesAuditsAndReturnsTheBoard()
    {
        var project = StoredProject();

        var board = await Handler(Lina).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, null), CancellationToken.None);

        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], board.Epics.Select(epic => epic.Name));
        Assert.Contains(board.Stories, story => story.Key == "HU-5" && story.Title == "Conector con el ERP");
        Assert.Equal(2, board.Version);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.project.optional_phase_added", "project", project.Id.ToString(), "success"), entry);
        Assert.Equal(["quotedScope", "epics", "stories", "milestones", "paymentPlan"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task WithoutProjectsManageItIsForbidden()
    {
        var project = StoredProject();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler(Lina, ProjectsPermissions.Read, ProjectsPermissions.Work)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, null), CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
        AssertNothingHappened();
        Assert.Equal(2, project.Epics.Count);
    }

    [Fact]
    public async Task AnUnknownProjectIs404()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, Guid.CreateVersion7(), IntegrationsPhase, 1, null), CancellationToken.None));

        Assert.Equal("projects.project.not_found", error.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task AStaleVersionIs412()
    {
        var project = StoredProject();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, MobilePhase, 2, null), CancellationToken.None));

        Assert.Equal("concurrency.conflict", error.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task AnAlreadyAddedPhaseIs409AndAMandatoryOneIs422()
    {
        var project = StoredProject();

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, MobilePhase, 1, null), CancellationToken.None));
        var notOptional = await Assert.ThrowsAsync<ProjectsDomainException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, DiscoveryPhase, 1, null), CancellationToken.None));

        Assert.Equal("projects.project.phase_already_added", conflict.Code);
        Assert.Equal("projects.project.phase_not_optional", notOptional.Code);
        AssertNothingHappened();
        Assert.Equal(1, project.Version);
    }

    // Tarjeta 812: el tablero de la respuesta necesita el estimado. Si no se puede calcular, no se guarda la fase: guardarla y fallar después
    // dejaría un 409 al reintentar. 40 000 000 h en el ítem suelto no caben en minutos de un int.
    [Fact]
    public async Task APhaseOnAScopeWhoseEstimateOverflowsIsNotSaved()
    {
        var project = StoredProject(looseItemHours: 40_000_000m);

        await Assert.ThrowsAsync<OverflowException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, null), CancellationToken.None));

        AssertNothingHappened();
    }

    [Fact]
    public async Task ACallerWithoutMembershipStillAdds()
    {
        var project = StoredProject();

        await Handler(memberId: null).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, null), CancellationToken.None);

        var activity = Assert.Single(project.PullActivity());
        Assert.Null(activity.ActorMemberId);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AddingAPhaseToAPausedProjectIs422PausedBeforeThe409()
    {
        var project = StoredProject();
        project.Pause(Lina, Now);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, MobilePhase, project.Version, null), CancellationToken.None));

        Assert.Equal("projects.project.paused", error.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task AddingWithoutABodyFreezesAFixedAmountMilestone()
    {
        var project = StoredProject();

        await Handler(Lina).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, null), CancellationToken.None);

        var milestone = Assert.Single(_added.Stored);
        Assert.Equal(
            (Tenant, project.Id, IntegrationsPhase, "Integraciones", OptionalPhasePaymentPlan.FixedAmount),
            (milestone.TenantId, milestone.ProjectId, milestone.PhaseId, milestone.Name, milestone.PaymentPlan));
        Assert.Equal(
            (1_234_567m, 1_234_567m, 0m, 234_567.73m),
            (milestone.Base, milestone.TaxableBase, milestone.ExemptBase, milestone.TaxAmount));
        Assert.Equal(["quotedScope", "epics", "stories", "milestones", "paymentPlan"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData("RecalculatePercentages")]
    [InlineData("recalculatepercentages")]
    public async Task TheChosenPaymentPlanIsKept(string paymentPlan)
    {
        var project = StoredProject();

        await Handler(Lina).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, new AddProjectOptionalPhaseRequest(paymentPlan)),
            CancellationToken.None);

        Assert.Equal(OptionalPhasePaymentPlan.RecalculatePercentages, Assert.Single(_added.Stored).PaymentPlan);
    }

    [Theory]
    [InlineData("Half")]
    [InlineData("")]
    [InlineData("1")]
    public async Task AnUnknownPaymentPlanIs422OnItsField(string paymentPlan)
    {
        var project = StoredProject();
        var command = new AddProjectOptionalPhaseCommand(
            Tenant, project.Id, IntegrationsPhase, 1, new AddProjectOptionalPhaseRequest(paymentPlan));

        var error = await Assert.ThrowsAsync<ValidationException>(() => Handler(Lina).HandleAsync(command, CancellationToken.None));
        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler(Lina, ProjectsPermissions.Read)
            .HandleAsync(command with { ProjectId = Guid.CreateVersion7() }, CancellationToken.None));

        Assert.Equal("PaymentPlan", Assert.Single(error.Errors).PropertyName);
        Assert.Equal("authorization.denied", forbidden.Code);
        AssertNothingHappened();
        Assert.Equal(1, project.Version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("RecalculatePercentages")]
    public async Task AnExecutedProjectAddsThePhaseWithoutAMilestone(string? paymentPlan)
    {
        var project = StoredProject();
        _plans.Plans[project.QuotationId!.Value] =
            new ProjectsBillingPlan(ProjectBillingMode.Executed, "COP", false, [], null, [], null, null, 0);

        var board = await Handler(Lina).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, new AddProjectOptionalPhaseRequest(paymentPlan)),
            CancellationToken.None);

        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], board.Epics.Select(epic => epic.Name));
        Assert.Empty(_added.Stored);
        Assert.Equal(["quotedScope", "epics", "stories"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AMissingPriceSavesNothing()
    {
        var project = StoredProject();
        _plans.OptionalPhases.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Handler(Lina).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, null), CancellationToken.None));

        AssertNothingHappened();
    }

    /// <summary>Consumo de horas (tarjeta 790): la fase sube el estimado de 1920 a 2400, así que puede bajar el nivel sin avisar.</summary>
    [Fact]
    public async Task AddingThePhaseLowersTheLevelInSilence()
    {
        var project = StoredProject();
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        void Log(int minutes) => _entries.Stored.Add(
            project.LogTime(project.Stories[0].Id, Lina, new TimeEntryValues(today, minutes, null), today, Now));
        Task SaveHoursAsync() => Hours().SaveAsync(Tenant, project.Id, Now, CancellationToken.None);
        Log(1440);
        Log(481);
        await SaveHoursAsync();

        await Handler(Lina).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1, null), CancellationToken.None);

        Assert.Equal(HoursStatus.AtRisk, Assert.Single(_notices.Stored).Level);
        Assert.Equal([HoursStatus.Over], _events.Events.Select(published => published.Status));

        Log(480);
        await SaveHoursAsync();

        Assert.Equal(
            [(HoursStatus.Over, 1921, 1920), (HoursStatus.Over, 2401, 2400)],
            _events.Events.Select(published => (published.Status, published.LoggedMinutes, published.EstimatedMinutes)));
    }
}
