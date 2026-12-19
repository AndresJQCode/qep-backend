using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19 (historia nueva fuera del alcance, borrar y épicas), pasos 4 y 5: el orden de los handlers de crear y borrar
/// una historia con los puertos como dobles. El proyecto en blanco no tiene factoría de dominio hasta la rebanada 4: lo cubre la prueba
/// de integración.</summary>
public sealed class ProjectBoardWritesHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000c2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000c3");
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeServiceTypeRepository _types = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private Project StoredProject()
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
        _projects.Add(project);
        return project;
    }

    private ServiceType StoredType(bool archived)
    {
        var type = ServiceType.Create(
            Tenant, "Desarrollo móvil", new ServiceVariantSnapshot(Guid.CreateVersion7(), Guid.CreateVersion7(), "Desarrollo", "SRV-001"), Now);
        if (archived)
        {
            type.Archive(Now);
        }

        _types.Add(type);
        return type;
    }

    private CreateProjectStoryHandler CreateHandler()
    {
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Manage);
        return new CreateProjectStoryHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _types,
            _unitOfWork,
            _audit,
            new CreateProjectStoryValidator(),
            new ProjectsCaller(new FakeMembershipDirectory(Lina), context),
            new ProjectStoryDetailComposer(context, _members, _types));
    }

    [Fact]
    public async Task AnArchivedServiceTypeIsServiceTypeNotFound()
    {
        var project = StoredProject();
        var archived = StoredType(archived: true);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateHandler().HandleAsync(
            new CreateProjectStoryCommand(
                Tenant, project.Id, 1, new CreateProjectStoryRequest("Integración con la pasarela de pagos", null, archived.Id)),
            CancellationToken.None));

        Assert.Equal("projects.story.service_type_not_found", exception.Code);
        Assert.Equal(["ServiceTypeId"], exception.FieldErrors.Keys);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(project.Stories);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public async Task AnUnknownServiceTypeIsServiceTypeNotFound()
    {
        var project = StoredProject();

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateHandler().HandleAsync(
            new CreateProjectStoryCommand(
                Tenant, project.Id, 1, new CreateProjectStoryRequest("Integración con la pasarela de pagos", null, Guid.CreateVersion7())),
            CancellationToken.None));

        Assert.Equal("projects.story.service_type_not_found", exception.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }
}
