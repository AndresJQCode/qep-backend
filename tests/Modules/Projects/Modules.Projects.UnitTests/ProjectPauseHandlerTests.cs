using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-20 (pausar y reanudar), paso 5: el orden de los errores, la auditoría, la pausa sin membresía y el tablero que
/// devuelven los dos casos de uso, con los puertos como dobles. El tablero se compone con el compositor de verdad.</summary>
public sealed class ProjectPauseHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private Project StoredProject(bool paused = false)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            Lina,
            Now);
        project.PullActivity();
        if (paused)
        {
            project.Pause(Lina, Now);
        }

        _projects.Add(project);
        return project;
    }

    private PauseProjectHandler PauseHandler(Guid? memberId = null, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.Manage] : permissions);
        return new PauseProjectHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _unitOfWork,
            _audit,
            new ProjectsCaller(new FakeMembershipDirectory(memberId), context),
            TestBoardComposer.Create(context, _members));
    }

    private ResumeProjectHandler ResumeHandler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.Manage] : permissions);
        return new ResumeProjectHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now.AddHours(1)),
            _projects,
            _unitOfWork,
            _audit,
            TestBoardComposer.Create(context, _members));
    }

    private void AssertNothingHappened()
    {
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task PausingSavesAuditsAndReturnsThePausedBoard()
    {
        var project = StoredProject();
        _members.Names[Lina] = "Lina Líder";

        var board = await PauseHandler(Lina).HandleAsync(new PauseProjectCommand(Tenant, project.Id, 1), CancellationToken.None);

        Assert.Equal("Paused", board.Status);
        Assert.Equal(2, board.Version);
        Assert.Equal(Now, board.PausedAt);
        Assert.Equal("Lina Líder", board.PausedByName);
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], board.AllowedActions);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.project.paused", "project", project.Id.ToString(), "success"), entry);
        Assert.Equal(["status", "pausedAt", "pausedByMemberId"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task PausingReturnsTheBoardWithWhatTheCallerCouldDoOnceResumed()
    {
        var project = StoredProject();

        var board = await PauseHandler(Lina).HandleAsync(new PauseProjectCommand(Tenant, project.Id, 1), CancellationToken.None);

        Assert.Equal(["Update", "Resume", "Close", "Cancel"], board.AllowedActions);
        Assert.Equal(["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"], board.PausedActions);
    }

    [Fact]
    public async Task ResumingReturnsTheBoardWithNoPausedActions()
    {
        var project = StoredProject(paused: true);

        var board = await ResumeHandler().HandleAsync(new ResumeProjectCommand(Tenant, project.Id, 2), CancellationToken.None);

        Assert.NotNull(board.PausedActions);
        Assert.Empty(board.PausedActions);
    }

    [Fact]
    public async Task ACallerWithoutMembershipStillPausesWithoutPauser()
    {
        var project = StoredProject();

        var board = await PauseHandler(memberId: null).HandleAsync(
            new PauseProjectCommand(Tenant, project.Id, 1), CancellationToken.None);

        Assert.Equal("Paused", board.Status);
        Assert.Null(board.PausedByName);
        Assert.Null(project.PausedByMemberId);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task PausingTwiceIs422AlreadyPaused()
    {
        var project = StoredProject(paused: true);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => PauseHandler(Lina)
            .HandleAsync(new PauseProjectCommand(Tenant, project.Id, project.Version), CancellationToken.None));

        Assert.Equal("projects.project.already_paused", error.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task ResumingSavesAuditsAndReturnsTheActiveBoard()
    {
        var project = StoredProject(paused: true);

        var board = await ResumeHandler().HandleAsync(new ResumeProjectCommand(Tenant, project.Id, 2), CancellationToken.None);

        Assert.Equal("Active", board.Status);
        Assert.Equal(3, board.Version);
        Assert.Null(board.PausedAt);
        Assert.Null(board.PausedByName);
        Assert.Equal(["Pause", "Close", "Cancel"], board.AllowedActions.TakeLast(3));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.project.resumed", "project", project.Id.ToString(), "success"), entry);
        Assert.Equal(["status", "pausedAt", "pausedByMemberId"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ResumingAnActiveProjectIs422NotPaused()
    {
        var project = StoredProject();

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => ResumeHandler()
            .HandleAsync(new ResumeProjectCommand(Tenant, project.Id, 1), CancellationToken.None));

        Assert.Equal("projects.project.not_paused", error.Code);
        AssertNothingHappened();
    }

    [Theory]
    [InlineData(ProjectStatus.Closed)]
    [InlineData(ProjectStatus.Cancelled)]
    public async Task PausingOrResumingAFinishedProjectIs409InvalidTransition(ProjectStatus status)
    {
        var project = StoredProject();
        if (status == ProjectStatus.Closed)
        {
            project.Close(DateOnly.FromDateTime(Now.UtcDateTime), null, null, false, DateOnly.FromDateTime(Now.UtcDateTime), Now);
        }
        else
        {
            project.Cancel("Sin presupuesto", null, Now);
        }

        var pause = await Assert.ThrowsAsync<ResourceConflictException>(() => PauseHandler(Lina)
            .HandleAsync(new PauseProjectCommand(Tenant, project.Id, project.Version), CancellationToken.None));
        var resume = await Assert.ThrowsAsync<ResourceConflictException>(() => ResumeHandler()
            .HandleAsync(new ResumeProjectCommand(Tenant, project.Id, project.Version), CancellationToken.None));

        Assert.Equal("projects.project.invalid_transition", pause.Code);
        Assert.Equal("projects.project.invalid_transition", resume.Code);
        Assert.Equal(status, project.Status);
        AssertNothingHappened();
    }

    [Fact]
    public async Task WithoutProjectsManagePauseAndResumeAreForbidden()
    {
        var project = StoredProject();
        string[] permissions = [ProjectsPermissions.Read, ProjectsPermissions.Work];

        var pause = await Assert.ThrowsAsync<RequestForbiddenException>(() => PauseHandler(Lina, permissions)
            .HandleAsync(new PauseProjectCommand(Tenant, project.Id, 1), CancellationToken.None));
        var resume = await Assert.ThrowsAsync<RequestForbiddenException>(() => ResumeHandler(permissions)
            .HandleAsync(new ResumeProjectCommand(Tenant, project.Id, 1), CancellationToken.None));

        Assert.Equal("authorization.denied", pause.Code);
        Assert.Equal("authorization.denied", resume.Code);
        AssertNothingHappened();
        Assert.Equal(ProjectStatus.Active, project.Status);
    }

    [Fact]
    public async Task AnUnknownProjectIs404AndAStaleVersionIs412()
    {
        var project = StoredProject(paused: true);

        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => PauseHandler(Lina)
            .HandleAsync(new PauseProjectCommand(Tenant, Guid.CreateVersion7(), 1), CancellationToken.None));
        var pauseStale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => PauseHandler(Lina)
            .HandleAsync(new PauseProjectCommand(Tenant, project.Id, 1), CancellationToken.None));
        var resumeStale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => ResumeHandler()
            .HandleAsync(new ResumeProjectCommand(Tenant, project.Id, 1), CancellationToken.None));

        Assert.Equal("projects.project.not_found", missing.Code);
        Assert.Equal("concurrency.conflict", pauseStale.Code);
        Assert.Equal("concurrency.conflict", resumeStale.Code);
        AssertNothingHappened();
    }
}
