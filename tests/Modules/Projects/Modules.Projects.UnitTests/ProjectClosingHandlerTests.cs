using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-26 (tarjeta 804): cerrar, cancelar y reabrir por sus casos de uso, con los puertos como dobles.</summary>
public sealed class ProjectClosingHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();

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
}
