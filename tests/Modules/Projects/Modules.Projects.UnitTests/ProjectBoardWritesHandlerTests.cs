using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19 (historia nueva fuera del alcance, borrar y épicas), pasos 4 y 5: el orden de los handlers de crear y borrar
/// una historia con los puertos como dobles. El proyecto en blanco también se prueba aquí (tarjeta 643): toma el tipo por defecto.</summary>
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
    private readonly FakeProjectStoryTimeProbe _time = new();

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

    private Project StoredBlankProject()
    {
        var project = Project.CreateBlank(Tenant, "Soporte mensual", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private ServiceType StoredTypeOf(Guid tenantId, string name, bool isDefault = false)
    {
        var type = ServiceType.Create(
            tenantId, name, new ServiceVariantSnapshot(Guid.CreateVersion7(), Guid.CreateVersion7(), name, "SRV-001"), Now);
        if (isDefault)
        {
            type.MarkDefault(Now);
        }

        _types.Add(type);
        return type;
    }

    private Task<ProjectStoryResult> CreateStoryAsync(Project project, Guid? serviceTypeId) => CreateHandler().HandleAsync(
        new CreateProjectStoryCommand(
            Tenant, project.Id, project.Version, new CreateProjectStoryRequest("Integración con la pasarela de pagos", null, serviceTypeId)),
        CancellationToken.None);

    [Fact]
    public async Task ABlankProjectTakesTheDefaultServiceTypeWhenNoneIsSent()
    {
        var project = StoredBlankProject();
        StoredTypeOf(Tenant, "Desarrollo");
        var support = StoredTypeOf(Tenant, "Soporte", isDefault: true);

        await CreateStoryAsync(project, null);

        Assert.Equal(support.Id, project.Stories.Single().ServiceTypeId);
        Assert.Equal(["title", "serviceTypeId"], _audit.ChangedFields.Single());
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ABlankProjectWithoutADefaultServiceTypeIsServiceTypeRequired()
    {
        var project = StoredBlankProject();
        StoredTypeOf(Tenant, "Desarrollo");

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateStoryAsync(project, null));

        Assert.Equal("projects.story.service_type_required", exception.Code);
        Assert.Equal(["ServiceTypeId"], exception.FieldErrors.Keys);
        AssertNothingSavedOrAudited();
        Assert.Empty(project.Stories);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("archived")]
    [InlineData("other-tenant")]
    public async Task ABlankProjectRejectsAnUnusableServiceType(string kind)
    {
        var project = StoredBlankProject();
        StoredTypeOf(Tenant, "Soporte", isDefault: true);
        var unusable = kind switch
        {
            "archived" => StoredType(archived: true).Id,
            "other-tenant" => StoredTypeOf(Guid.CreateVersion7(), "Ajeno").Id,
            _ => Guid.CreateVersion7(),
        };

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateStoryAsync(project, unusable));

        Assert.Equal("projects.story.service_type_not_found", exception.Code);
        Assert.Equal(["ServiceTypeId"], exception.FieldErrors.Keys);
        AssertNothingSavedOrAudited();
        Assert.Empty(project.Stories);
    }

    [Fact]
    public async Task AQuotationProjectDoesNotTakeTheDefaultServiceType()
    {
        var project = StoredProject();
        StoredTypeOf(Tenant, "Soporte", isDefault: true);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateStoryAsync(project, null));

        Assert.Equal("projects.story.service_type_required", exception.Code);
        AssertNothingSavedOrAudited();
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
            new ProjectStoryDetailComposer(context, _projects, _members, _types, _time));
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

    private DeleteProjectStoryHandler DeleteHandler()
    {
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Manage);
        return new DeleteProjectStoryHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _time,
            _unitOfWork,
            _audit,
            TestBoardComposer.Create(context, _members));
    }

    [Fact]
    public async Task AStoryWithTimeCannotBeDeleted()
    {
        var project = StoredProject();
        var added = project.AddStory("Integración con la pasarela de pagos", null, Guid.CreateVersion7(), Lina, Now);
        project.PullActivity();
        _time.WithTime.Add(added.Id);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => DeleteHandler().HandleAsync(
            new DeleteProjectStoryCommand(Tenant, project.Id, added.Id, project.Version), CancellationToken.None));

        Assert.Equal("projects.story.has_time", exception.Code);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Contains(project.Stories, story => story.Id == added.Id);
    }

    [Fact]
    public async Task DeletingAnAddedStoryWithoutTimeRemovesItAndAudits()
    {
        var project = StoredProject();
        var added = project.AddStory("Integración con la pasarela de pagos", null, Guid.CreateVersion7(), Lina, Now);
        project.PullActivity();

        var board = await DeleteHandler().HandleAsync(
            new DeleteProjectStoryCommand(Tenant, project.Id, added.Id, project.Version), CancellationToken.None);

        Assert.DoesNotContain(board.Stories, story => story.Id == added.Id);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(("projects.story.deleted", "story", added.Id.ToString()), (_audit.Entries.Single().Action, _audit.Entries.Single().ResourceType, _audit.Entries.Single().ResourceId));
    }

    private CreateProjectEpicHandler CreateEpicHandler()
    {
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Manage);
        return new CreateProjectEpicHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _unitOfWork,
            _audit,
            new ProjectEpicWriteValidator(),
            TestBoardComposer.Create(context, _members));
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

    private Project PausedProject()
    {
        var project = StoredProject();
        project.Pause(Lina, Now);
        return project;
    }

    private void AssertNothingSavedOrAudited()
    {
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task CreatingAStoryOnAPausedProjectIs422PausedBeforeTheServiceTypeLookup()
    {
        var project = PausedProject();
        var archived = StoredType(archived: true);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateHandler().HandleAsync(
            new CreateProjectStoryCommand(
                Tenant, project.Id, project.Version, new CreateProjectStoryRequest("Integración con la pasarela de pagos", null, archived.Id)),
            CancellationToken.None));

        Assert.Equal("projects.project.paused", exception.Code);
        AssertNothingSavedOrAudited();
        Assert.Empty(project.Stories);
    }

    [Fact]
    public async Task DeletingAStoryOnAPausedProjectIs422Paused()
    {
        var project = StoredProject();
        var added = project.AddStory("Integración con la pasarela de pagos", null, Guid.CreateVersion7(), Lina, Now);
        project.PullActivity();
        project.Pause(Lina, Now);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => DeleteHandler().HandleAsync(
            new DeleteProjectStoryCommand(Tenant, project.Id, added.Id, project.Version), CancellationToken.None));

        Assert.Equal("projects.project.paused", exception.Code);
        AssertNothingSavedOrAudited();
        Assert.Contains(project.Stories, story => story.Id == added.Id);
    }

    [Fact]
    public async Task CreatingAnEpicOnAPausedProjectIs422Paused()
    {
        var project = PausedProject();

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateEpicHandler().HandleAsync(
            new CreateProjectEpicCommand(Tenant, project.Id, project.Version, new ProjectEpicWriteRequest("Soporte")),
            CancellationToken.None));

        Assert.Equal("projects.project.paused", exception.Code);
        AssertNothingSavedOrAudited();
        Assert.Empty(project.Epics);
    }

    [Fact]
    public async Task RenamingAnEpicOnAPausedProjectIs422Paused()
    {
        var project = StoredProject();
        var epic = project.AddEpic("Soporte", Now);
        project.Pause(Lina, Now);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => RenameEpicHandler().HandleAsync(
            new RenameProjectEpicCommand(Tenant, project.Id, epic.Id, project.Version, new ProjectEpicWriteRequest("Soporte posterior")),
            CancellationToken.None));

        Assert.Equal("projects.project.paused", exception.Code);
        AssertNothingSavedOrAudited();
        Assert.Equal("Soporte", epic.Name);
    }

    [Fact]
    public async Task AStaleVersionOnAPausedProjectIs412()
    {
        var project = PausedProject();

        var exception = await Assert.ThrowsAsync<RequestConcurrencyException>(() => CreateEpicHandler().HandleAsync(
            new CreateProjectEpicCommand(Tenant, project.Id, 1, new ProjectEpicWriteRequest("Soporte")),
            CancellationToken.None));

        Assert.Equal("concurrency.conflict", exception.Code);
        AssertNothingSavedOrAudited();
    }
}
