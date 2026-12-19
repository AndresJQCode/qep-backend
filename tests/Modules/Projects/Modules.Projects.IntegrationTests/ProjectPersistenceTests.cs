using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que el repositorio guarda y lee de un proyecto (spec 2026-12-19). Aquí lo guardado es lo que se prueba: ida y vuelta por la
/// interfaz del repositorio y el 409 que sale del índice único por cotización.</summary>
public sealed class ProjectPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    private static readonly Guid IntegrationsPhase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    private static readonly Guid ServiceTypeA = Guid.Parse("01900000-0000-7000-8000-000000000e01");

    private static QuotedItem Item(string id, string text, Guid? serviceType) =>
        new(Guid.Parse(id), text, null, serviceType, [new QuotedEstimate(Developer, 8m)]);

    internal static QuotedScope SampleScope() => new(
        [
            new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true,
                [Item("01900000-0000-7000-8000-000000000d01", "Talleres con el cliente", ServiceTypeA), Item("01900000-0000-7000-8000-000000000d02", "Mapa de procesos", ServiceTypeA)]),
            new QuotedPhase(MobilePhase, "App móvil", true, true, [Item("01900000-0000-7000-8000-000000000d03", "App iOS y Android", null)]),
            new QuotedPhase(IntegrationsPhase, "Integraciones", true, false, [Item("01900000-0000-7000-8000-000000000d04", "Conector con el ERP", null)]),
        ],
        [Item("01900000-0000-7000-8000-000000000d05", "Capacitación", null)],
        "El cliente aporta el contenido.",
        "No incluye hosting.");

    internal static Project NewProject(Guid tenant, Guid quotationId, string name = "Portal de pacientes") =>
        Project.CreateFromQuotation(
            tenant,
            name,
            Responsible,
            new ProjectQuotationOrigin(quotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            SampleScope(),
            Responsible,
            DateTimeOffset.UtcNow);

    internal static async Task SaveAsync(IServiceProvider services, Project project)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectRepository>().Add(project);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AProjectRoundTripsWithItsEpicsStoriesAndQuotedScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7());

        await SaveAsync(factory.Services, saved);

        await using var scope = factory.Services.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(found);
        Assert.Equal(saved.Name, found.Name);
        Assert.Equal(ProjectStatus.Active, found.Status);
        Assert.Equal(1, found.Version);
        Assert.Equal(saved.QuotationNumber, found.QuotationNumber);
        Assert.Equal(saved.CustomerName, found.CustomerName);
        Assert.Equal(
            saved.Epics.Select(epic => (epic.Id, epic.Name, epic.Position, epic.SourcePhaseId)),
            found.Epics.OrderBy(epic => epic.Position).Select(epic => (epic.Id, epic.Name, epic.Position, epic.SourcePhaseId)));
        Assert.Equal(
            saved.Stories.Select(story => (story.Number, story.Title, story.Column, story.SourceItemId, story.ServiceTypeId, story.EpicId)),
            found.Stories.OrderBy(story => story.Number).Select(story => (story.Number, story.Title, story.Column, story.SourceItemId, story.ServiceTypeId, story.EpicId)));
        Assert.Equal(saved.QuotedScope, found.QuotedScope);
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(OtherTenantId), saved.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ASecondProjectForTheSameQuotationIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var quotationId = Guid.CreateVersion7();
        await SaveAsync(factory.Services, NewProject(Tenant, quotationId));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => SaveAsync(factory.Services, NewProject(Tenant, quotationId, "Otro")));

        Assert.Equal("projects.project.quotation_has_project", conflict.Code);
    }

    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");

    [Fact]
    public async Task AStoryRoundTripsWithItsCriteriaAndActivity()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7());
        await SaveAsync(factory.Services, saved);
        var storyId = saved.Stories[0].Id;
        var epicId = saved.Epics[1].Id;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
                .FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(project);
            project.EditStory(
                storyId,
                Walter,
                new StoryEdit(
                    "Talleres de descubrimiento",
                    "Como coordinadora quiero agendar los talleres para validar el alcance.",
                    epicId,
                    new DateOnly(2027, 3, 15),
                    [new AcceptanceCriterionInput(null, "Agenda enviada al cliente", true), new AcceptanceCriterionInput(null, "Acta firmada", false)]),
                Walter,
                DateTimeOffset.UtcNow);
            project.MoveStory(storyId, StoryColumn.InReview, Walter, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
                .SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var repository = read.ServiceProvider.GetRequiredService<IProjectRepository>();
        var found = await repository.FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(found);
        Assert.Equal(3, found.Version);
        var story = Assert.Single(found.Stories, candidate => candidate.Id == storyId);
        Assert.Equal("Talleres de descubrimiento", story.Title);
        Assert.Equal("Como coordinadora quiero agendar los talleres para validar el alcance.", story.Description);
        Assert.Equal(new DateOnly(2027, 3, 15), story.DueDate);
        Assert.Equal(epicId, story.EpicId);
        Assert.Equal(Walter, story.AssigneeMemberId);
        Assert.Equal(StoryColumn.InReview, story.Column);
        Assert.Equal(4, story.ActivityCount);
        Assert.Equal(["Agenda enviada al cliente", "Acta firmada"], story.Criteria.Select(criterion => criterion.Text));
        Assert.Equal([true, false], story.Criteria.Select(criterion => criterion.Done));
        Assert.Equal([1, 2], story.Criteria.Select(criterion => criterion.Position));

        var activity = await repository.ListActivityAsync(Tenant, storyId, TestContext.Current.CancellationToken);
        Assert.Equal(
            [StoryActivityKind.Moved, StoryActivityKind.Edited, StoryActivityKind.Assigned, StoryActivityKind.Created],
            activity.Select(row => row.Kind));
        Assert.Equal([4, 3, 2, 1], activity.Select(row => row.Ordinal));
        Assert.All(activity.Take(3), row => Assert.Equal(Walter, row.ActorMemberId));
        Assert.Equal(StoryColumn.ToDo, activity[0].FromColumn);
        Assert.Equal(StoryColumn.InReview, activity[0].ToColumn);
        Assert.Empty(await repository.ListActivityAsync(Guid.Parse(OtherTenantId), storyId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AConcurrentStoryChangeIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7());
        await SaveAsync(factory.Services, saved);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstProject = await first.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
        var secondProject = await second.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(firstProject);
        Assert.NotNull(secondProject);
        firstProject.MoveStory(saved.Stories[0].Id, StoryColumn.Done, Walter, DateTimeOffset.UtcNow);
        await first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);

        secondProject.MoveStory(saved.Stories[1].Id, StoryColumn.InProgress, Walter, DateTimeOffset.UtcNow);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }
}
