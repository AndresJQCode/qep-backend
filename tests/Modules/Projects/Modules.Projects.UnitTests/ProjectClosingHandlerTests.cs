using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-26 (tarjeta 804): cerrar, cancelar y reabrir por sus casos de uso, con los puertos como dobles.</summary>
public sealed class ProjectClosingHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Ada = Guid.Parse("01900000-0000-7000-8000-0000000000f5");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid ClosingId = Guid.Parse("01900000-0000-7000-8000-000000000b03");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000ff");
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 26);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectChargeNumberGenerator _numbers = new();
    private readonly FakeProjectChargeEventPublisher _events = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectHoursNoticeRepository _notices = new();
    private readonly FakeProjectHoursEventPublisher _hoursEvents = new();
    private readonly FakeProjectSupportNoticeMarks _supportMarks = new();
    private readonly FakeProjectSupportEventPublisher _supportEvents = new();
    private readonly FakeStoryTimerRepository _timers;

    public ProjectClosingHandlerTests() => _timers = new FakeStoryTimerRepository(_projects);

    private Project StoredProject()
    {
        var project = Project.CreateBlank(Tenant, "En blanco", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);
        project.AddEpic("Diseño", Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private RenameProjectEpicHandler RenameEpicHandler()
    {
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Manage);
        return new RenameProjectEpicHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _unitOfWork,
            _audit,
            new ProjectEpicWriteValidator(),
            TestBoardComposer.Create(context, _members));
    }

    private static FakeExecutionContext Manager(Guid? tenant = null) => new(tenant ?? Tenant, ProjectsPermissions.Manage);

    private ProjectBillingPlanReader Reader() => new(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());

    private ProjectChargeWriter Writer(IExecutionContext context) => new(
        new FakeClock(Now),
        context,
        _unitOfWork,
        _charges,
        _projects,
        _numbers,
        _entries,
        _audit,
        _events,
        new FakeProjectBillingCutMarks(),
        new ProjectsCaller(new FakeMembershipDirectory(Walter), context),
        TestChargeComposer.Create(_charges, _members, plans: _plans),
        TestChargeComposer.PreInvoices(audit: _audit, context: context),
        TestChargeComposer.Gates(),
        TestChargeComposer.PurchaseOrders(_charges, context));

    private ProjectBoardComposer Composer(IExecutionContext context) =>
        TestBoardComposer.Create(context, _members, _entries, _timers, Walter, charges: _charges, plans: _plans);

    private CloseProjectHandler CloseHandler(IExecutionContext? context = null, DateTimeOffset? at = null)
    {
        context ??= Manager();
        return new(
            context,
            new FakeTenantModules(),
            new FakeTenantClock(at ?? Now),
            _projects,
            _timers,
            Reader(),
            Writer(context),
            new ProjectSupportNoticeWriter(_unitOfWork, new FakeProjectSupportFeed(), _supportMarks, _supportEvents),
            _audit,
            new ProjectsCaller(new FakeMembershipDirectory(Walter), context),
            Composer(context),
            new CloseProjectValidator());
    }

    private Task<ProjectBoardDto> CloseAsync(Project project, DateOnly? closedOn = null, string? note = null) =>
        CloseHandler().HandleAsync(
            new CloseProjectCommand(Tenant, project.Id, project.Version, new CloseProjectRequest(closedOn ?? Today, note)),
            CancellationToken.None);

    private static ProjectsBillingMilestone Milestone(Guid id, string name, ProjectMilestoneTrigger trigger) =>
        new(id, name, trigger, null, null, null, new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null));

    private void SeedPlan(params ProjectsBillingMilestone[] milestones) =>
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "COP", false, milestones, null, [], null, null, 0);

    // Un plan sin hitos y con los días de soporte cotizados: cerrar no cobra nada.
    // El soporte lleva su monto: sin él, un cierre que lo cobrara por error seguiría en verde.
    private void SeedSupportPlan(int days) => _plans.Plans[QuotationId] = new ProjectsBillingPlan(
        ProjectBillingMode.Fixed, "COP", false, [], new ProjectsBillingAmounts(900m, 900m, 0m, 0m, null), [], null, null, days);

    private void SeedClosingPlan() => SeedPlan(Milestone(ClosingId, "Saldo final", ProjectMilestoneTrigger.Closing));

    // Un proyecto cotizado con todas sus historias hechas.
    private Project Quoted(bool done = true)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            Responsible,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(Guid.CreateVersion7(), "Diseño", false, true,
                    [new QuotedItem(Guid.CreateVersion7(), "Talleres", null, null, [new QuotedEstimate(Guid.CreateVersion7(), 2m)])])],
                [], string.Empty, string.Empty),
            null,
            Now);
        if (done)
        {
            foreach (var story in project.Stories.ToList())
            {
                project.MoveStory(story.Id, StoryColumn.Done, false, Walter, Now);
            }
        }

        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private void AssertNothingSaved()
    {
        Assert.Empty(_charges.Stored);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_events.MilestonesDue);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task ClosingChargesTheClosingMilestone()
    {
        SeedPlan(
            Milestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval),
            Milestone(ClosingId, "Saldo final", ProjectMilestoneTrigger.Closing));
        var project = Quoted();
        var closedOn = Today.AddDays(-2);

        var board = await CloseAsync(project, closedOn, "Entregado");

        var charge = Assert.Single(_charges.Stored);
        Assert.Equal(
            (ProjectChargeKind.Milestone, ProjectChargeStatus.Confirmed, (Guid?)ClosingId, "Saldo final"),
            (charge.Kind, charge.Status, charge.MilestoneId, charge.Concept));
        Assert.Equal((5000000m, 950000m), (charge.Base, charge.TaxAmount));
        Assert.Equal(Walter, charge.CreatedByMemberId);
        Assert.Equal(
            ["projects.charge.created", "projects.project.closed"],
            _audit.Entries.Select(entry => entry.Action).Order(StringComparer.Ordinal));
        var closed = _audit.Entries.FindIndex(entry => entry.Action == "projects.project.closed");
        Assert.Equal(("project", project.Id.ToString()), (_audit.Entries[closed].ResourceType, _audit.Entries[closed].ResourceId));
        Assert.Equal(["status", "closedOn", "closingNote"], _audit.ChangedFields[closed]);
        Assert.Equal((ClosingId, charge.Id, "Saldo final", closedOn), Assert.Single(_events.MilestonesDue));
        Assert.Equal((1, 1), (_unitOfWork.Saves, _unitOfWork.Commits));
        Assert.Equal((ProjectStatus.Closed, (DateOnly?)closedOn, "Entregado"), (project.Status, project.ClosedOn, project.ClosingNote));
        Assert.Equal(("Closed", (DateOnly?)closedOn, "Entregado"), (board.Status, board.ClosedOn, board.ClosingNote));
        Assert.Equal(["Reopen"], board.AllowedActions);
    }

    [Theory]
    [InlineData("Confirmed", 1)]
    [InlineData("Invoiced", 1)]
    [InlineData("Paid", 1)]
    [InlineData("VoidedAfterMarked", 2)]
    [InlineData("VoidedWithoutCharging", 1)]
    public async Task ReopeningAndClosingAgainDoesNotChargeTwice(string state, int chargesAfter)
    {
        SeedClosingPlan();
        var project = Quoted();
        if (state == "VoidedWithoutCharging")
        {
            _charges.Add(ProjectCharge.BornVoided(
                Tenant, project.Id, 9, "Saldo final", "COP", new ProjectChargeAmounts(5000000m, 5000000m, 0m, 950000m),
                ClosingId, null, "No se cobra", Now));
        }

        await CloseAsync(project);
        var charge = _charges.Stored[0];
        if (state is "Invoiced" or "Paid")
        {
            charge.SetInvoice("FV-1", Today, Walter, InvoiceGates.Of(), Now);
        }

        if (state == "Paid")
        {
            charge.SetPayment(Today, null, Today, Now);
        }

        if (state == "VoidedAfterMarked")
        {
            charge.Void("Se cerró por error", InvoiceGates.Of(), Now.AddMinutes(1));
        }

        project.Reopen(Walter, Now);

        await CloseAsync(project);

        Assert.Equal(chargesAfter, _charges.Stored.Count);
    }

    [Theory]
    [InlineData("Blank")]
    [InlineData("Executed")]
    [InlineData("OnlyAdvance")]
    public async Task AProjectWithoutAClosingMilestoneClosesWithoutCharging(string kind)
    {
        if (kind == "Executed")
        {
            _plans.Plans[QuotationId] = new ProjectsBillingPlan(ProjectBillingMode.Executed, "COP", false, [], null, [], null, null, 0);
        }
        else
        {
            SeedPlan(Milestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval));
        }

        var project = kind == "Blank" ? StoredProject() : Quoted();

        var board = await CloseAsync(project);

        Assert.Equal("Closed", board.Status);
        Assert.Empty(_charges.Stored);
        Assert.Empty(_events.MilestonesDue);
        Assert.Equal(0, _numbers.Locks);
        Assert.Equal(1, await _numbers.NextAsync(Tenant, CancellationToken.None));
        Assert.Equal((1, 1), (_unitOfWork.Saves, _unitOfWork.Commits));
        if (kind == "Blank")
        {
            Assert.Equal(0, _plans.FindCalls);
        }
    }

    [Fact]
    public async Task ATimerStartedMeanwhileHoldsTheClosing()
    {
        SeedClosingPlan();
        var project = Quoted();
        // El arranque que iba en vuelo confirma mientras el cierre espera la fila del proyecto.
        _unitOfWork.OnStatusLock = _ => _timers.Stored.Add(project.StartTimer(project.Stories[0].Id, Walter, Now));

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => CloseAsync(project));

        Assert.Equal("projects.project.timer_running", error.Code);
        Assert.Equal(ProjectStatus.Active, project.Status);
        AssertNothingSaved();
    }

    [Fact]
    public async Task TheClosingDayIsTheOneOfTheCompany()
    {
        SeedClosingPlan();
        var project = Quoted();
        // En Bogotá todavía es el 26.
        var at = new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);
        Task<ProjectBoardDto> Close(DateOnly closedOn) => CloseHandler(at: at).HandleAsync(
            new CloseProjectCommand(Tenant, project.Id, project.Version, new CloseProjectRequest(closedOn, null)),
            CancellationToken.None);

        var future = await Assert.ThrowsAsync<ProjectsDomainException>(() => Close(new DateOnly(2026, 12, 27)));
        Assert.Equal("validation.failed", future.Code);
        Assert.Equal(["ClosedOn"], future.FieldErrors.Keys);
        AssertNothingSaved();

        Assert.Equal("Closed", (await Close(Today)).Status);
    }

    [Fact]
    public async Task TheClosingErrorsComeInTheOrderOfTheContract()
    {
        SeedClosingPlan();
        var open = Quoted(done: false);
        _timers.Stored.Add(open.StartTimer(open.Stories[0].Id, Walter, Now));
        var closed = Quoted();
        closed.Close(Today, null, Walter, false, Today, Now);
        var unknown = Guid.CreateVersion7();
        var body = new CloseProjectRequest(Today, null);
        Task<ProjectBoardDto> Send(CloseProjectCommand command, IExecutionContext? context = null) =>
            CloseHandler(context).HandleAsync(command, CancellationToken.None);

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(() => Send(
            new CloseProjectCommand(Tenant, unknown, 9, new CloseProjectRequest(null, null)),
            new FakeExecutionContext(Tenant, ProjectsPermissions.Work)));
        var foreign = await Assert.ThrowsAsync<RequestForbiddenException>(() => Send(
            new CloseProjectCommand(OtherTenant, unknown, 9, new CloseProjectRequest(null, null))));
        await Assert.ThrowsAsync<ValidationException>(() => Send(
            new CloseProjectCommand(Tenant, unknown, 9, new CloseProjectRequest(null, null))));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Send(
            new CloseProjectCommand(Tenant, unknown, 9, body)));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Send(
            new CloseProjectCommand(Tenant, closed.Id, 1, body)));
        var again = await Assert.ThrowsAsync<ResourceConflictException>(() => Send(
            new CloseProjectCommand(Tenant, closed.Id, closed.Version, body)));
        var stories = await Assert.ThrowsAsync<ProjectsDomainException>(() => Send(
            new CloseProjectCommand(Tenant, open.Id, open.Version, body)));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("authorization.denied", foreign.Code);
        Assert.Equal("projects.project.not_found", missing.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.invalid_transition", again.Code);
        Assert.Equal("projects.project.stories_open", stories.Code);
        AssertNothingSaved();
    }

    private CancelProjectHandler CancelHandler(IExecutionContext? context = null)
    {
        context ??= Manager();
        return new(
            context,
            new FakeTenantModules(),
            new FakeTenantClock(Now),
            _projects,
            _timers,
            _entries,
            _unitOfWork,
            TestHoursWriter.Create(_unitOfWork, _projects, _entries, _notices, _hoursEvents),
            _audit,
            new ProjectsCaller(new FakeMembershipDirectory(Walter), context),
            Composer(context),
            new CancelProjectValidator());
    }

    private ReopenProjectHandler ReopenHandler(IExecutionContext? context = null)
    {
        context ??= Manager();
        return new(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _unitOfWork,
            _audit,
            new ProjectsCaller(new FakeMembershipDirectory(Walter), context),
            Composer(context));
    }

    private Task<ProjectBoardDto> CancelAsync(Project project) => CancelHandler().HandleAsync(
        new CancelProjectCommand(Tenant, project.Id, project.Version, new CancelProjectRequest("El cliente no sigue")),
        CancellationToken.None);

    private Task<ProjectBoardDto> ReopenAsync(Project project) => ReopenHandler().HandleAsync(
        new ReopenProjectCommand(Tenant, project.Id, project.Version), CancellationToken.None);

    private ProjectCharge ChargedClosing(Project project)
    {
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Saldo final", "COP",
            new ProjectChargeAmounts(5000000m, 5000000m, 0m, 950000m), ClosingId, null, Now, null);
        _charges.Add(charge);
        return charge;
    }

    [Fact]
    public async Task CancellingStopsEveryTimerAndKeepsTheirTime()
    {
        SeedClosingPlan();
        var project = Quoted();
        var other = Quoted();
        var story = project.Stories[0].Id;
        _timers.Stored.Add(project.StartTimer(story, Walter, Now.AddSeconds(-61)));
        _timers.Stored.Add(project.StartTimer(story, Ada, Now.AddMinutes(-30)));
        var elsewhere = other.StartTimer(other.Stories[0].Id, Responsible, Now.AddMinutes(-5));
        _timers.Stored.Add(elsewhere);

        var board = await CancelAsync(project);

        Assert.Equal("Cancelled", board.Status);
        Assert.Equal(
            [(Walter, 2), (Ada, 30)],
            _entries.Added.OrderBy(entry => entry.Minutes).Select(entry => (entry.MemberId, entry.Minutes)));
        Assert.Equal([elsewhere], _timers.Stored);
        Assert.Equal(
            [
                "projects.project.cancelled",
                "projects.time_entry.created",
                "projects.time_entry.created",
                "projects.timer.stopped",
                "projects.timer.stopped",
            ],
            _audit.Entries.Select(entry => entry.Action).Order(StringComparer.Ordinal));
        var cancelled = _audit.Entries.FindIndex(entry => entry.Action == "projects.project.cancelled");
        Assert.Equal(["status", "cancelledAt", "cancelReason"], _audit.ChangedFields[cancelled]);
        Assert.Equal((1, 1), (_unitOfWork.Saves, _unitOfWork.Commits));
    }

    [Fact]
    public async Task CancellingStopsATimerStartedWhileItWaitedForTheProject()
    {
        SeedClosingPlan();
        var project = Quoted();
        // El arranque que iba en vuelo confirma mientras el cancelar espera la fila del proyecto.
        _unitOfWork.OnStatusLock = _ => _timers.Stored.Add(project.StartTimer(project.Stories[0].Id, Walter, Now.AddMinutes(-10)));

        await CancelAsync(project);

        Assert.Equal([project.Id], _unitOfWork.LockedStatuses);
        Assert.Empty(_timers.Stored);
        var entry = Assert.Single(_entries.Added);
        Assert.Equal((Walter, 10), (entry.MemberId, entry.Minutes));
    }

    [Fact]
    public async Task CancellingLeavesTheChargesAlone()
    {
        SeedPlan(
            Milestone(ClosingId, "Saldo final", ProjectMilestoneTrigger.Closing),
            Milestone(AdvanceId, "Retenido", ProjectMilestoneTrigger.Closing));
        var project = Quoted();
        var charge = ChargedClosing(project);
        var version = charge.Version;

        await CancelAsync(project);

        Assert.Equal([charge], _charges.Stored);
        Assert.Equal((ProjectChargeStatus.Confirmed, version), (charge.Status, charge.Version));
        Assert.Empty(_events.MilestonesDue);
        Assert.Equal(0, _numbers.Locks);
    }

    // El proyecto estima 120 minutos: el 75 % son 90.
    [Fact]
    public async Task CancellingATimerThatCrossesNotifies()
    {
        SeedClosingPlan();
        var project = Quoted();
        _timers.Stored.Add(project.StartTimer(project.Stories[0].Id, Walter, Now.AddMinutes(-90)));

        await CancelAsync(project);

        var published = Assert.Single(_hoursEvents.Events);
        Assert.Equal((project.Id, HoursStatus.AtRisk, 90), (published.ProjectId, published.Status, published.LoggedMinutes));
    }

    [Fact]
    public async Task ReopeningKeepsTheCharges()
    {
        SeedClosingPlan();
        var project = Quoted();
        await CloseAsync(project);
        var charge = Assert.Single(_charges.Stored);
        var version = charge.Version;

        var board = await ReopenAsync(project);

        Assert.Equal("Active", board.Status);
        Assert.Equal([charge], _charges.Stored);
        Assert.Equal((ProjectChargeStatus.Confirmed, version), (charge.Status, charge.Version));
        Assert.Equal("projects.project.reopened", _audit.Entries[^1].Action);
        Assert.Equal(["status", "closedOn", "closingNote", "cancelledAt", "cancelReason"], _audit.ChangedFields[^1]);
    }

    [Fact]
    public async Task TheOtherErrorsComeInOrder()
    {
        var active = Quoted();
        var cancelled = Quoted();
        cancelled.Cancel("Sin presupuesto", Walter, Now);
        var unknown = Guid.CreateVersion7();
        var body = new CancelProjectRequest("Sin presupuesto");
        var worker = new FakeExecutionContext(Tenant, ProjectsPermissions.Work);
        Task<ProjectBoardDto> Cancel(CancelProjectCommand command, IExecutionContext? context = null) =>
            CancelHandler(context).HandleAsync(command, CancellationToken.None);
        Task<ProjectBoardDto> Reopen(ReopenProjectCommand command, IExecutionContext? context = null) =>
            ReopenHandler(context).HandleAsync(command, CancellationToken.None);

        var forbiddenCancel = await Assert.ThrowsAsync<RequestForbiddenException>(() => Cancel(
            new CancelProjectCommand(Tenant, unknown, 9, new CancelProjectRequest(null)), worker));
        var forbiddenReopen = await Assert.ThrowsAsync<RequestForbiddenException>(() => Reopen(
            new ReopenProjectCommand(Tenant, unknown, 9), worker));
        await Assert.ThrowsAsync<ValidationException>(() => Cancel(
            new CancelProjectCommand(Tenant, unknown, 9, new CancelProjectRequest(null))));
        var missingCancel = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Cancel(
            new CancelProjectCommand(Tenant, unknown, 9, body)));
        var missingReopen = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Reopen(
            new ReopenProjectCommand(Tenant, unknown, 9)));
        var staleCancel = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Cancel(
            new CancelProjectCommand(Tenant, cancelled.Id, 1, body)));
        var staleReopen = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Reopen(
            new ReopenProjectCommand(Tenant, active.Id, 99)));
        var cancelAgain = await Assert.ThrowsAsync<ResourceConflictException>(() => Cancel(
            new CancelProjectCommand(Tenant, cancelled.Id, cancelled.Version, body)));
        var reopenActive = await Assert.ThrowsAsync<ResourceConflictException>(() => Reopen(
            new ReopenProjectCommand(Tenant, active.Id, active.Version)));

        Assert.All([forbiddenCancel, forbiddenReopen], error => Assert.Equal("authorization.denied", error.Code));
        Assert.All([missingCancel, missingReopen], error => Assert.Equal("projects.project.not_found", error.Code));
        Assert.All([staleCancel, staleReopen], error => Assert.Equal("concurrency.conflict", error.Code));
        Assert.All([cancelAgain, reopenActive], error => Assert.Equal("projects.project.invalid_transition", error.Code));
        AssertNothingSaved();
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Una escritura del tablero cualquiera: todas pasan por la misma comprobación de estado antes del agregado.
    [Fact]
    public async Task ABoardWriteOnAFinishedProjectIs409AfterTheVersion()
    {
        var project = StoredProject();
        project.Cancel("Sin presupuesto", null, Now);
        var epic = project.Epics[0].Id;
        var body = new ProjectEpicWriteRequest("Otro nombre");

        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => RenameEpicHandler().HandleAsync(
            new RenameProjectEpicCommand(Tenant, project.Id, epic, 1, body), CancellationToken.None));
        var finished = await Assert.ThrowsAsync<ResourceConflictException>(() => RenameEpicHandler().HandleAsync(
            new RenameProjectEpicCommand(Tenant, project.Id, epic, project.Version, body), CancellationToken.None));

        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.finished", finished.Code);
        Assert.Equal("Diseño", project.Epics[0].Name);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData(1, 0, "2026-12-27")]
    [InlineData(7, 0, "2027-01-02")]
    [InlineData(15, -10, "2026-12-31")]
    public async Task AShortTermIsNotifiedWithTheClosing(int days, int closedDaysFromToday, string endsOn)
    {
        SeedSupportPlan(days);
        var project = Quoted();

        await CloseAsync(project, Today.AddDays(closedDaysFromToday));

        var closing = Assert.Single(project.PullStatusChanges());
        Assert.Equal(
            new FakeProjectSupportEventPublisher.Ending(
                Tenant, project.Id, "Portal", Responsible, closing.Id, DateOnly.Parse(endsOn, CultureInfo.InvariantCulture)),
            Assert.Single(_supportEvents.Events));
        Assert.Equal((1, 1), (_unitOfWork.Saves, _unitOfWork.Commits));
        Assert.Empty(_charges.Stored);
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(0, 0)]
    [InlineData(5, -10)]
    public async Task ALongerOrFinishedTermIsNotNotifiedOnClosing(int days, int closedDaysFromToday)
    {
        SeedSupportPlan(days);
        var project = Quoted();

        await CloseAsync(project, Today.AddDays(closedDaysFromToday));

        Assert.Empty(_supportEvents.Events);
        Assert.Empty(_supportMarks.Marked);
    }

    [Fact]
    public async Task ClosingAgainOnTheSameDateNotifiesAgain()
    {
        SeedSupportPlan(7);
        var project = Quoted();

        await CloseAsync(project);
        await ReopenAsync(project);
        await CloseAsync(project);

        Assert.Equal(2, _supportEvents.Events.Count);
        Assert.Single(_supportEvents.Events.Select(published => published.EndsOn).Distinct());
        Assert.NotEqual(_supportEvents.Events[0].ClosingId, _supportEvents.Events[1].ClosingId);
    }

    [Fact]
    public async Task AClosingThatFailsNotifiesNothing()
    {
        SeedSupportPlan(7);
        var project = Quoted();
        _unitOfWork.OnStatusLock = _ => _timers.Stored.Add(project.StartTimer(project.Stories[0].Id, Walter, Now));

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => CloseAsync(project));

        Assert.Equal("projects.project.timer_running", error.Code);
        Assert.Empty(_supportMarks.Marked);
        Assert.Empty(_supportEvents.Events);
    }

    [Fact]
    public async Task ABlankProjectClosesWithoutReadingAPlan()
    {
        await CloseAsync(StoredProject());

        Assert.Equal(0, _plans.FindCalls);
        Assert.Empty(_supportEvents.Events);
    }

    [Fact]
    public async Task CancellingNotifiesNothing()
    {
        SeedSupportPlan(7);

        await CancelAsync(Quoted());

        Assert.Empty(_supportMarks.Marked);
        Assert.Empty(_supportEvents.Events);
    }
}
