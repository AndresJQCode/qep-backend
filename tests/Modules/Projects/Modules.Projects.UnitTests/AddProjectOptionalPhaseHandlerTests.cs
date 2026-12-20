using BuildingBlocks.Application;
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
    private readonly FakeProjectsMemberDirectory _members = new();

    private static QuotedItem Item(string text) =>
        new(Guid.CreateVersion7(), text, null, Guid.CreateVersion7(), [new QuotedEstimate(Developer, 8m)]);

    private Project StoredProject()
    {
        var scope = new QuotedScope(
            [
                new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item("Talleres con el cliente"), Item("Mapa de procesos")]),
                new QuotedPhase(MobilePhase, "App móvil", true, true, [Item("App iOS y Android")]),
                new QuotedPhase(IntegrationsPhase, "Integraciones", true, false, [Item("Conector con el ERP")]),
            ],
            [Item("Capacitación")],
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

    private AddProjectOptionalPhaseHandler Handler(Guid? memberId = null, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.Manage] : permissions);
        return new AddProjectOptionalPhaseHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now.AddDays(2)),
            _projects,
            _unitOfWork,
            _audit,
            new ProjectsCaller(new FakeMembershipDirectory(memberId), context),
            TestBoardComposer.Create(context, _members));
    }

    private void AssertNothingHappened()
    {
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AddingTheOptionalPhaseSavesAuditsAndReturnsTheBoard()
    {
        var project = StoredProject();

        var board = await Handler(Lina).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1), CancellationToken.None);

        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], board.Epics.Select(epic => epic.Name));
        Assert.Contains(board.Stories, story => story.Key == "HU-5" && story.Title == "Conector con el ERP");
        Assert.Equal(2, board.Version);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.project.optional_phase_added", "project", project.Id.ToString(), "success"), entry);
        Assert.Equal(["quotedScope", "epics", "stories"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task WithoutProjectsManageItIsForbidden()
    {
        var project = StoredProject();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler(Lina, ProjectsPermissions.Read, ProjectsPermissions.Work)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1), CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
        AssertNothingHappened();
        Assert.Equal(2, project.Epics.Count);
    }

    [Fact]
    public async Task AnUnknownProjectIs404()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, Guid.CreateVersion7(), IntegrationsPhase, 1), CancellationToken.None));

        Assert.Equal("projects.project.not_found", error.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task AStaleVersionIs412()
    {
        var project = StoredProject();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, MobilePhase, 2), CancellationToken.None));

        Assert.Equal("concurrency.conflict", error.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task AnAlreadyAddedPhaseIs409AndAMandatoryOneIs422()
    {
        var project = StoredProject();

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, MobilePhase, 1), CancellationToken.None));
        var notOptional = await Assert.ThrowsAsync<ProjectsDomainException>(() => Handler(Lina)
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, DiscoveryPhase, 1), CancellationToken.None));

        Assert.Equal("projects.project.phase_already_added", conflict.Code);
        Assert.Equal("projects.project.phase_not_optional", notOptional.Code);
        AssertNothingHappened();
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public async Task ACallerWithoutMembershipStillAdds()
    {
        var project = StoredProject();

        await Handler(memberId: null).HandleAsync(
            new AddProjectOptionalPhaseCommand(Tenant, project.Id, IntegrationsPhase, 1), CancellationToken.None);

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
            .HandleAsync(new AddProjectOptionalPhaseCommand(Tenant, project.Id, MobilePhase, project.Version), CancellationToken.None));

        Assert.Equal("projects.project.paused", error.Code);
        AssertNothingHappened();
    }
}
