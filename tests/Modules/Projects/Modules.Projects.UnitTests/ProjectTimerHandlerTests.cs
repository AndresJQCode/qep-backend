using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-20 (cronómetro y registro de tiempo), paso 7: consultar, arrancar y detener. El orden de los errores, el cambio de
/// historia, la misma historia, la pausa y la auditoría, con los puertos como dobles.</summary>
public sealed class ProjectTimerHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeStoryTimerRepository _timers;
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectHoursNoticeRepository _notices = new();
    private readonly FakeProjectHoursEventPublisher _events = new();

    public ProjectTimerHandlerTests() => _timers = new FakeStoryTimerRepository(_projects);

    private Project StoredProject(bool paused = false)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true,
                    [
                        new QuotedItem(Guid.CreateVersion7(), "Talleres con el cliente", null, null, [new QuotedEstimate(Developer, 8m)]),
                        new QuotedItem(Guid.CreateVersion7(), "Mapa de procesos", null, null, [new QuotedEstimate(Developer, 8m)]),
                    ]),
                ],
                [],
                string.Empty,
                string.Empty),
            Responsible,
            Now);
        project.PullActivity();
        if (paused)
        {
            project.Pause(null, Now);
        }

        _projects.Add(project);
        return project;
    }

    private static (FakeExecutionContext Context, ProjectsCaller Caller) Caller(Guid? memberId, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.Work] : permissions);
        return (context, new ProjectsCaller(new FakeMembershipDirectory(memberId), context));
    }

    private ProjectHoursWriter Hours() => TestHoursWriter.Create(_unitOfWork, _projects, _entries, _notices, _events);

    private StartStoryTimerHandler StartHandler(DateTimeOffset now, Guid? memberId = null, params string[] permissions)
    {
        var (context, caller) = Caller(memberId ?? Walter, permissions);
        return new StartStoryTimerHandler(
            context, new FakeTenantModules(), new FakeTenantClock(now), _projects, _timers, _entries, Hours(), _audit, caller);
    }

    private StopMyTimerHandler StopHandler(DateTimeOffset now, Guid? memberId = null, params string[] permissions)
    {
        var (context, caller) = Caller(memberId ?? Walter, permissions);
        return new StopMyTimerHandler(
            context, new FakeTenantModules(), new FakeTenantClock(now), _timers, _entries, Hours(), _audit, caller);
    }

    private GetMyTimerHandler GetHandler(Guid? memberId = null, params string[] permissions)
    {
        var (context, caller) = Caller(memberId ?? Walter, permissions);
        return new GetMyTimerHandler(context, new FakeTenantModules(), caller, _timers);
    }

    private static StartStoryTimerCommand Start(Project project, int storyIndex) =>
        new(Tenant, project.Id, project.Stories[storyIndex].Id);

    [Fact]
    public async Task StartingCreatesTheTimerAuditsAndReturnsItWithKeyAndNames()
    {
        var project = StoredProject();

        var dto = await StartHandler(Now).HandleAsync(Start(project, 0), CancellationToken.None);

        Assert.Equal(
            new RunningTimerDto(project.Id, "Portal de pacientes", project.Stories[0].Id, "HU-1", "Talleres con el cliente", Now), dto);
        var timer = Assert.Single(_timers.Stored);
        Assert.Equal((Walter, project.Stories[0].Id, Now), (timer.MemberId, timer.StoryId, timer.StartedAt));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.timer.started", "timer", timer.Id.ToString(), "success"), entry);
        Assert.Equal(["storyId", "startedAt"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public async Task StartingOnAnotherStoryStopsThePreviousAndLogsIt()
    {
        var project = StoredProject();
        var previous = project.StartTimer(project.Stories[1].Id, Walter, Now.AddMinutes(-10));
        _timers.Stored.Add(previous);

        var dto = await StartHandler(Now).HandleAsync(Start(project, 0), CancellationToken.None);

        Assert.Equal("HU-1", dto.StoryKey);
        Assert.Equal([previous], _timers.Removed);
        var entry = Assert.Single(_entries.Added);
        Assert.Equal((TimeEntrySource.Timer, 10, new DateOnly(2026, 12, 20), project.Stories[1].Id, Walter), (entry.Source, entry.Minutes, entry.Date, entry.StoryId, entry.MemberId));
        var running = Assert.Single(_timers.Stored);
        Assert.Equal(project.Stories[0].Id, running.StoryId);
        Assert.Equal(
            [
                (Tenant, "projects.timer.stopped", "timer", previous.Id.ToString(), "success"),
                (Tenant, "projects.time_entry.created", "time_entry", entry.Id.ToString(), "success"),
                (Tenant, "projects.timer.started", "timer", running.Id.ToString(), "success"),
            ],
            _audit.Entries);
        Assert.Equal(["timer"], _audit.ChangedFields[0]);
        Assert.Equal(["date", "minutes", "source"], _audit.ChangedFields[1]);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task StartingTheStoryThatIsAlreadyRunningReturnsItUntouched()
    {
        var project = StoredProject();
        var previous = project.StartTimer(project.Stories[0].Id, Walter, Now.AddMinutes(-5));
        _timers.Stored.Add(previous);

        var dto = await StartHandler(Now).HandleAsync(Start(project, 0), CancellationToken.None);

        Assert.Equal(Now.AddMinutes(-5), dto.StartedAt);
        Assert.Equal("HU-1", dto.StoryKey);
        Assert.Empty(_entries.Added);
        Assert.Empty(_timers.Removed);
        Assert.Empty(_timers.Added);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task StartingOnAPausedProjectIs422AndLeavesThePreviousRunning()
    {
        var other = StoredProject();
        var paused = StoredProject(paused: true);
        var previous = other.StartTimer(other.Stories[0].Id, Walter, Now.AddMinutes(-10));
        _timers.Stored.Add(previous);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => StartHandler(Now).HandleAsync(Start(paused, 0), CancellationToken.None));

        Assert.Equal("projects.project.paused", error.Code);
        Assert.Equal([previous], _timers.Stored);
        Assert.Empty(_timers.Removed);
        Assert.Empty(_entries.Added);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task StartingOnAFinishedProjectIs409AndLeavesThePreviousRunning()
    {
        var other = StoredProject();
        var finished = StoredProject();
        finished.Cancel("Sin presupuesto", null, Now);
        var previous = other.StartTimer(other.Stories[0].Id, Walter, Now.AddMinutes(-10));
        _timers.Stored.Add(previous);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(
            () => StartHandler(Now).HandleAsync(Start(finished, 0), CancellationToken.None));

        Assert.Equal("projects.project.finished", error.Code);
        Assert.Equal([previous], _timers.Stored);
        Assert.Empty(_timers.Removed);
        Assert.Empty(_entries.Added);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task StartingWhileTheProjectClosesIs409()
    {
        var project = StoredProject();
        // Se cargó activo, pero el cierre confirmó antes de que éste retuviera la fila.
        _unitOfWork.StatusUnderLock = ProjectStatus.Closed;

        var error = await Assert.ThrowsAsync<ResourceConflictException>(
            () => StartHandler(Now).HandleAsync(Start(project, 0), CancellationToken.None));

        Assert.Equal("projects.project.finished", error.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task StoppingWorksOnAFinishedProject()
    {
        var project = StoredProject();
        _timers.Stored.Add(project.StartTimer(project.Stories[0].Id, Walter, Now));
        project.Cancel("Sin presupuesto", null, Now);
        _unitOfWork.StatusUnderLock = ProjectStatus.Cancelled;

        var dto = await StopHandler(Now.AddMinutes(30)).HandleAsync(new StopMyTimerCommand(Tenant), CancellationToken.None);

        Assert.Equal(30, dto?.Minutes);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task StartingWithoutMembershipIs403AndUnknownStoryIs404()
    {
        var project = StoredProject();
        var (context, caller) = Caller(null);
        var withoutMembership = new StartStoryTimerHandler(
            context, new FakeTenantModules(), new FakeTenantClock(Now), _projects, _timers, _entries, Hours(), _audit, caller);

        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => withoutMembership.HandleAsync(Start(project, 0), CancellationToken.None));
        var unknownStory = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => StartHandler(Now).HandleAsync(new StartStoryTimerCommand(Tenant, project.Id, Guid.CreateVersion7()), CancellationToken.None));
        var unknownProject = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => StartHandler(Now).HandleAsync(new StartStoryTimerCommand(Tenant, Guid.CreateVersion7(), Guid.CreateVersion7()), CancellationToken.None));

        Assert.Equal("authorization.denied", denied.Code);
        Assert.Equal("projects.story.not_found", unknownStory.Code);
        Assert.Equal("projects.project.not_found", unknownProject.Code);
        Assert.Empty(_timers.Stored);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task StoppingCreatesAnEntryWithRoundedMinutesOnTheLocalStartDate()
    {
        var project = StoredProject();
        project.PullActivity();
        _entries.Stored.Add(project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(new DateOnly(2026, 12, 18), 15, null), new DateOnly(2026, 12, 20), Now));
        var started = new DateTimeOffset(2026, 12, 20, 4, 30, 0, TimeSpan.Zero);
        var timer = project.StartTimer(project.Stories[0].Id, Walter, started);
        _timers.Stored.Add(timer);

        var dto = await StopHandler(new DateTimeOffset(2026, 12, 20, 4, 55, 10, TimeSpan.Zero)).HandleAsync(
            new StopMyTimerCommand(Tenant), CancellationToken.None);

        Assert.NotNull(dto);
        var entry = Assert.Single(_entries.Added);
        Assert.Equal(
            new StoppedTimerDto(project.Id, project.Stories[0].Id, entry.Id, new DateOnly(2026, 12, 19), 26, 41), dto);
        Assert.Equal(TimeEntrySource.Timer, entry.Source);
        Assert.Equal([timer], _timers.Removed);
        Assert.Equal(
            [
                (Tenant, "projects.timer.stopped", "timer", timer.Id.ToString(), "success"),
                (Tenant, "projects.time_entry.created", "time_entry", entry.Id.ToString(), "success"),
            ],
            _audit.Entries);
        Assert.Equal(["date", "minutes", "source"], _audit.ChangedFields[1]);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task StoppingWorksOnAPausedProjectWithoutLoadingIt()
    {
        var project = StoredProject();
        var timer = project.StartTimer(project.Stories[0].Id, Walter, Now);
        _timers.Stored.Add(timer);
        project.Pause(null, Now.AddMinutes(1));

        var dto = await StopHandler(Now.AddMinutes(30)).HandleAsync(new StopMyTimerCommand(Tenant), CancellationToken.None);

        Assert.NotNull(dto);
        Assert.Equal(30, dto.Minutes);
        Assert.Equal(30, dto.StoryLoggedMinutes);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task WithoutATimerOrMembershipGetAndStopReturnNull()
    {
        StoredProject();

        Assert.Null(await GetHandler().HandleAsync(new GetMyTimerQuery(Tenant), CancellationToken.None));
        Assert.Null(await StopHandler(Now).HandleAsync(new StopMyTimerCommand(Tenant), CancellationToken.None));

        var (context, caller) = Caller(null);
        Assert.Null(await new GetMyTimerHandler(context, new FakeTenantModules(), caller, _timers)
            .HandleAsync(new GetMyTimerQuery(Tenant), CancellationToken.None));
        Assert.Null(await new StopMyTimerHandler(
                context, new FakeTenantModules(), new FakeTenantClock(Now), _timers, _entries, Hours(), _audit, caller)
            .HandleAsync(new StopMyTimerCommand(Tenant), CancellationToken.None));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task GettingTheTimerReturnsItWithKeyAndNames()
    {
        var project = StoredProject();
        _timers.Stored.Add(project.StartTimer(project.Stories[1].Id, Walter, Now));

        var dto = await GetHandler().HandleAsync(new GetMyTimerQuery(Tenant), CancellationToken.None);

        Assert.Equal(
            new RunningTimerDto(project.Id, "Portal de pacientes", project.Stories[1].Id, "HU-2", "Mapa de procesos", Now), dto);
    }

    [Fact]
    public async Task WithoutProjectsWorkTheTimerRoutesAreForbidden()
    {
        var project = StoredProject();

        var start = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => StartHandler(Now, Walter, ProjectsPermissions.Read).HandleAsync(Start(project, 0), CancellationToken.None));
        var stop = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => StopHandler(Now, Walter, ProjectsPermissions.Read).HandleAsync(new StopMyTimerCommand(Tenant), CancellationToken.None));
        var get = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => GetHandler(Walter, ProjectsPermissions.Read).HandleAsync(new GetMyTimerQuery(Tenant), CancellationToken.None));

        Assert.All([start, stop, get], error => Assert.Equal("authorization.denied", error.Code));
    }

    // Consumo de horas (tarjeta 790). El proyecto de estas pruebas estima 960 minutos: el 75 % son 720.
    [Fact]
    public async Task StoppingATimerThatCrossesNotifies()
    {
        var project = StoredProject();
        _timers.Stored.Add(project.StartTimer(project.Stories[0].Id, Walter, Now.AddMinutes(-720)));
        // Detener se permite con el proyecto pausado, y sus horas cuentan igual.
        project.Pause(null, Now);

        await StopHandler(Now).HandleAsync(new StopMyTimerCommand(Tenant), CancellationToken.None);

        var published = Assert.Single(_events.Events);
        Assert.Equal((project.Id, HoursStatus.AtRisk, 720), (published.ProjectId, published.Status, published.LoggedMinutes));
    }

    [Fact]
    public async Task StartingElsewhereNotifiesTheProjectOfTheStoppedTimer()
    {
        var previous = StoredProject();
        var next = StoredProject();
        _timers.Stored.Add(previous.StartTimer(previous.Stories[0].Id, Walter, Now.AddMinutes(-720)));

        await StartHandler(Now).HandleAsync(Start(next, 0), CancellationToken.None);

        var published = Assert.Single(_events.Events);
        Assert.Equal((previous.Id, HoursStatus.AtRisk, 720), (published.ProjectId, published.Status, published.LoggedMinutes));
    }

    [Fact]
    public async Task StartingWithNothingRunningPublishesNothing()
    {
        var project = StoredProject();

        await StartHandler(Now).HandleAsync(Start(project, 0), CancellationToken.None);

        Assert.Equal(project.Id, Assert.Single(_timers.Stored).ProjectId);
        Assert.Empty(_events.Events);
    }
}
