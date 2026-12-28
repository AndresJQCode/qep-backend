using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Tarjeta 800: el orden de los errores, el guardado sin cambios, la auditoría, el proyecto pausado y el aviso de horas, con los
/// puertos como dobles y el validador y el compositor de verdad.</summary>
public sealed class UpdateProjectHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Ada = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 25);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    public UpdateProjectHandlerTests()
    {
        _members.Eligible.Add(new ProjectsMember(Walter, "Walter Trabajador", "walter@example.com"));
        _members.Eligible.Add(new ProjectsMember(Lina, "Lina Líder", "lina@example.com"));
        _members.Names[Walter] = "Walter Trabajador";
        _members.Names[Lina] = "Lina Líder";
    }

    private static QuotedItem Item(string text) =>
        new(Guid.CreateVersion7(), text, null, null, [new QuotedEstimate(Developer, 8m)]);

    /// <summary>1920 minutos estimados.</summary>
    private Project StoredProject(bool paused = false)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Walter,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([], [Item("Talleres"), Item("Mapa de procesos"), Item("App"), Item("Capacitación")], string.Empty, string.Empty),
            Walter,
            Now);
        project.PullActivity();
        if (paused)
        {
            project.Pause(Lina, Now);
        }

        _projects.Add(project);
        return project;
    }

    private (UpdateProjectHandler Handler, FakeExecutionContext Context) Handler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.Manage] : permissions);
        var handler = new UpdateProjectHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _members,
            _unitOfWork,
            _audit,
            new UpdateProjectValidator(),
            TestBoardComposer.Create(context, _members));
        return (handler, context);
    }

    private Task<ProjectBoardDto> UpdateAsync(Project project, string name, Guid responsibleMemberId) =>
        Handler().Handler.HandleAsync(
            new UpdateProjectCommand(Tenant, project.Id, project.Version, new UpdateProjectRequest(name, responsibleMemberId)),
            CancellationToken.None);

    private void AssertNothingHappened()
    {
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task UpdatingSavesAuditsAndReturnsTheBoard()
    {
        var project = StoredProject();
        var (handler, context) = Handler();

        var board = await handler.HandleAsync(
            new UpdateProjectCommand(Tenant, project.Id, 1, new UpdateProjectRequest("Portal de pacientes 2027", Lina)),
            CancellationToken.None);

        Assert.Equal("Portal de pacientes 2027", board.Name);
        Assert.Equal("Lina Líder", board.ResponsibleName);
        Assert.Equal(2, board.Version);
        Assert.Equal("COT-0001", board.QuotationNumber);
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.project.updated", "project", project.Id.ToString(), "success"), entry);
        Assert.Equal(["name", "responsibleMemberId"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(context.SubjectId, Assert.Single(_audit.Actors));
    }

    [Theory]
    [InlineData("Portal de pacientes 2027", false, "name")]
    [InlineData("Portal de pacientes", true, "responsibleMemberId")]
    public async Task TheAuditNamesOnlyWhatChanged(string name, bool handOver, string field)
    {
        var project = StoredProject();

        await UpdateAsync(project, name, handOver ? Lina : Walter);

        Assert.Equal([field], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task SavingWithoutChangesNeitherAuditsNorSaves()
    {
        var project = StoredProject();

        var board = await UpdateAsync(project, "  Portal de pacientes  ", Walter);

        Assert.Equal(1, board.Version);
        AssertNothingHappened();
    }

    [Fact]
    public async Task RenamingKeepsAResponsibleWhoCanNoLongerWork()
    {
        var project = StoredProject();
        _members.Eligible.RemoveAll(member => member.MemberId == Walter);

        var board = await UpdateAsync(project, "Portal 2027", Walter);

        Assert.Equal("Portal 2027", board.Name);
        Assert.Equal(Walter, project.ResponsibleMemberId);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ANewResponsibleWhoCannotWorkIsNotEligibleAndNothingChanges()
    {
        var project = StoredProject();

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => UpdateAsync(project, "Portal 2027", Ada));

        Assert.Equal("projects.project.responsible_not_eligible", error.Code);
        Assert.Equal(["ResponsibleMemberId"], error.FieldErrors.Keys);
        Assert.Equal("Portal de pacientes", project.Name);
        Assert.Equal(Walter, project.ResponsibleMemberId);
        AssertNothingHappened();
    }

    [Fact]
    public async Task APausedProjectIsUpdatedAndStaysPaused()
    {
        var project = StoredProject(paused: true);

        var board = await UpdateAsync(project, "Portal 2027", Lina);

        Assert.Equal("Paused", board.Status);
        Assert.Equal(3, board.Version);
        Assert.Equal("Portal 2027", board.Name);
    }

    [Fact]
    public async Task AFinishedProjectIsNotUpdated()
    {
        var project = StoredProject();
        project.Cancel("Sin presupuesto", null, Now);

        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Handler().Handler.HandleAsync(
            new UpdateProjectCommand(Tenant, project.Id, 1, new UpdateProjectRequest("Portal 2027", Lina)), CancellationToken.None));
        var finished = await Assert.ThrowsAsync<ResourceConflictException>(() => UpdateAsync(project, "Portal 2027", Ada));

        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.finished", finished.Code);
        Assert.Equal("Portal de pacientes", project.Name);
        AssertNothingHappened();
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var project = StoredProject();
        var unknown = Guid.CreateVersion7();
        var otherCompany = Guid.CreateVersion7();
        var valid = new UpdateProjectRequest("Portal 2027", Walter);
        Task<ProjectBoardDto> Send(UpdateProjectHandler handler, UpdateProjectCommand command) =>
            handler.HandleAsync(command, CancellationToken.None);

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(() => Send(
            Handler(ProjectsPermissions.Read, ProjectsPermissions.Work).Handler,
            new UpdateProjectCommand(Tenant, unknown, 9, new UpdateProjectRequest("", null))));
        var foreign = await Assert.ThrowsAsync<RequestForbiddenException>(() => Send(
            Handler().Handler,
            new UpdateProjectCommand(otherCompany, unknown, 9, new UpdateProjectRequest("", null))));
        await Assert.ThrowsAsync<ValidationException>(() => Send(
            Handler().Handler, new UpdateProjectCommand(Tenant, unknown, 9, new UpdateProjectRequest("", Walter))));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Send(
            Handler().Handler, new UpdateProjectCommand(Tenant, unknown, 9, valid)));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Send(
            Handler().Handler, new UpdateProjectCommand(Tenant, project.Id, 9, new UpdateProjectRequest("Portal 2027", Ada))));
        var staleUnchanged = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Send(
            Handler().Handler,
            new UpdateProjectCommand(Tenant, project.Id, 9, new UpdateProjectRequest("Portal de pacientes", Walter))));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("authorization.denied", foreign.Code);
        Assert.Equal("projects.project.not_found", missing.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("concurrency.conflict", staleUnchanged.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task TheNextHoursNoticeGoesToTheNewResponsible()
    {
        var project = StoredProject();
        var entries = new FakeTimeEntryRepository();
        var events = new FakeProjectHoursEventPublisher();
        var logged = project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(Today, 1440, null), Today, Now);
        entries.Stored.Add(logged);

        await UpdateAsync(project, "Portal 2027", Lina);
        await TestHoursWriter.Create(_unitOfWork, _projects, entries, events: events)
            .SaveAsync(Tenant, project.Id, Now, CancellationToken.None);

        var published = Assert.Single(events.Events);
        Assert.Equal(("Portal 2027", Lina), (published.ProjectName, published.ResponsibleMemberId));
        Assert.Equal(Walter, logged.MemberId);
    }
}
