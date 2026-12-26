using BuildingBlocks.Application;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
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

    /// <summary>Un proyecto desde cotización cuyo cliente es <paramref name="customerId"/>: guardar un proyecto toma el candado compartido del
    /// cliente y comprueba que exista, así que el id es el de un cliente sembrado (<see cref="SeedCustomerAsync"/>), no uno inventado.</summary>
    internal static Project NewProject(Guid tenant, Guid quotationId, Guid customerId, string name = "Portal de pacientes") =>
        Project.CreateFromQuotation(
            tenant,
            name,
            Responsible,
            new ProjectQuotationOrigin(quotationId, "COT-0001", customerId, "Verde Esencial S.A.S."),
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

    /// <summary>Un proyecto nuevo ya guardado en la empresa sembrada, con su cliente.</summary>
    internal static async Task<Project> SaveNewProjectAsync(QepApiFactory factory, string name = "Portal de pacientes")
    {
        var project = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."), name);
        await SaveAsync(factory.Services, project);
        return project;
    }

    [Fact]
    public async Task AProjectRoundTripsWithItsEpicsStoriesAndQuotedScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));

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
    public async Task FindIdForQuotationGivesTheProjectOfThatQuotationOnlyInItsTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var quotationId = Guid.CreateVersion7();
        var saved = NewProject(Tenant, quotationId, await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, saved);

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.Equal(saved.Id, await repository.FindIdForQuotationAsync(Tenant, quotationId, cancellationToken));
        Assert.Null(await repository.FindIdForQuotationAsync(Guid.Parse(OtherTenantId), quotationId, cancellationToken));
        Assert.Null(await repository.FindIdForQuotationAsync(Tenant, Guid.CreateVersion7(), cancellationToken));
    }

    [Fact]
    public async Task ASecondProjectForTheSameQuotationIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var quotationId = Guid.CreateVersion7();
        await SaveAsync(factory.Services, NewProject(Tenant, quotationId, await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S.")));

        var other = NewProject(Tenant, quotationId, await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."), "Otro");
        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => SaveAsync(factory.Services, other));

        Assert.Equal("projects.project.quotation_has_project", conflict.Code);
    }

    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");

    [Fact]
    public async Task TheDeliveryOfAnEpicRoundTrips()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var now = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 12, 22);
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        var epicId = saved.Epics[0].Id;
        foreach (var story in saved.Stories.Where(story => story.EpicId == epicId).ToList())
        {
            saved.MoveStory(story.Id, StoryColumn.Done, advancePending: false, Responsible, now);
        }

        await SaveAsync(factory.Services, saved);

        await ChangeAsync(factory, saved.Id, project =>
            project.DeliverEpic(epicId, today, "Marta Ruiz", "Acta firmada", Walter, today, now));

        var delivered = await ReadEpicAsync(factory, saved.Id, epicId);
        Assert.Equal(new PhaseDelivery(today, "Marta Ruiz", "Acta firmada", Walter, now), delivered.Delivery);

        await ChangeAsync(factory, saved.Id, project => Assert.True(project.RevertEpicDelivery(epicId, now)));

        Assert.Null((await ReadEpicAsync(factory, saved.Id, epicId)).Delivery);
    }

    [Fact]
    public async Task TheEndingOfAProjectRoundTrips()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var now = new DateTimeOffset(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 12, 26);
        var saved = Project.CreateBlank(
            Tenant, "Interno", Responsible, await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."), "Verde Esencial S.A.S.", now);
        await SaveAsync(factory.Services, saved);

        await ChangeAsync(factory, saved.Id, project =>
            project.Close(today, "Entregado y firmado", Walter, hasRunningTimer: false, today, now));
        var closed = await ReadProjectAsync(factory, saved.Id);
        Assert.Equal((ProjectStatus.Closed, (DateOnly?)today, "Entregado y firmado"), (closed.Status, closed.ClosedOn, closed.ClosingNote));

        await ChangeAsync(factory, saved.Id, project => project.Reopen(Walter, now.AddMinutes(1)));
        await ChangeAsync(factory, saved.Id, project => project.Cancel("El cliente no sigue", Walter, now.AddMinutes(2)));

        var cancelled = await ReadProjectAsync(factory, saved.Id);
        Assert.Equal(ProjectStatus.Cancelled, cancelled.Status);
        Assert.Null(cancelled.ClosedOn);
        Assert.Null(cancelled.ClosingNote);
        Assert.Equal(now.AddMinutes(2), cancelled.CancelledAt);
        Assert.Equal("El cliente no sigue", cancelled.CancelReason);

        await using var scope = factory.Services.CreateAsyncScope();
        var changes = await scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().StatusChanges
            .AsNoTracking()
            .Where(change => change.ProjectId == saved.Id)
            .OrderBy(change => change.OccurredAt)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(
            [
                (ProjectStatus.Closed, (DateOnly?)today, "Entregado y firmado", (Guid?)Walter),
                (ProjectStatus.Active, (DateOnly?)null, (string?)null, (Guid?)Walter),
                (ProjectStatus.Cancelled, (DateOnly?)null, "El cliente no sigue", (Guid?)Walter),
            ],
            changes.Select(change => (change.Status, change.ClosedOn, change.Reason, change.ActorMemberId)));
    }

    [Fact]
    public async Task TheStatusLocksNeedATransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        var cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => unitOfWork.HoldStatusAsync(Tenant, Guid.CreateVersion7(), cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => unitOfWork.LockStatusAsync(Tenant, Guid.CreateVersion7(), cancellationToken));
    }

    private static async Task<Project> ReadProjectAsync(QepApiFactory factory, Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, projectId, TestContext.Current.CancellationToken);
        Assert.NotNull(project);
        return project;
    }

    private static async Task ChangeAsync(QepApiFactory factory, Guid projectId, Action<Project> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, projectId, TestContext.Current.CancellationToken);
        Assert.NotNull(project);
        change(project);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<ProjectEpic> ReadEpicAsync(QepApiFactory factory, Guid projectId, Guid epicId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, projectId, TestContext.Current.CancellationToken);
        Assert.NotNull(project);
        return project.Epics.Single(epic => epic.Id == epicId);
    }

    [Fact]
    public async Task AStoryRoundTripsWithItsCriteriaAndActivity()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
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
                    null,
                    new DateOnly(2027, 3, 15),
                    [new AcceptanceCriterionInput(null, "Agenda enviada al cliente", true), new AcceptanceCriterionInput(null, "Acta firmada", false)]),
                Walter,
                DateTimeOffset.UtcNow);
            project.MoveStory(storyId, StoryColumn.InReview, false, Walter, DateTimeOffset.UtcNow);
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
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, saved);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstProject = await first.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
        var secondProject = await second.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(firstProject);
        Assert.NotNull(secondProject);
        firstProject.MoveStory(saved.Stories[0].Id, StoryColumn.Done, false, Walter, DateTimeOffset.UtcNow);
        await first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);

        secondProject.MoveStory(saved.Stories[1].Id, StoryColumn.InProgress, false, Walter, DateTimeOffset.UtcNow);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }

    private static async Task<Project> LoadAsync(AsyncServiceScope scope, Guid projectId)
    {
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, projectId, TestContext.Current.CancellationToken);
        Assert.NotNull(project);
        return project;
    }

    private static Task CommitAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);

    private const string ActivityRowsOfAStory = "SELECT count(*)::int AS \"Value\" FROM projects.project_story_activities WHERE story_id = {0}";
    private const string CriteriaRowsOfAStory = "SELECT count(*)::int AS \"Value\" FROM projects.project_story_criteria WHERE story_id = {0}";
    private const string StoryRows = "SELECT count(*)::int AS \"Value\" FROM projects.project_stories WHERE id = {0}";

    private static async Task<int> CountRowsAsync(QepApiFactory factory, string sql, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
        return (await context.Database
            .SqlQueryRaw<int>(sql, id)
            .ToListAsync(TestContext.Current.CancellationToken)).Single();
    }

    private const string DependencyRowsOfAStory =
        "SELECT count(*)::int AS \"Value\" FROM projects.project_story_dependencies WHERE story_id = {0} OR depends_on_story_id = {0}";

    [Fact]
    public async Task DependenciesRoundTripAndLeaveWithTheirStory()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = await SaveNewProjectAsync(factory);
        Guid first, middle, last;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            first = project.AddStory("Primera", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow).Id;
            middle = project.AddStory("Del medio", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow).Id;
            last = project.AddStory("Última", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow).Id;
            project.SetStoryDependencies(middle, [first], Walter, DateTimeOffset.UtcNow);
            project.SetStoryDependencies(last, [middle], Walter, DateTimeOffset.UtcNow);
            await CommitAsync(scope);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            Assert.Equal(
                [first],
                project.Stories.Single(story => story.Id == middle).Dependencies.Select(dependency => dependency.DependsOnStoryId));
            Assert.Equal(
                [middle],
                project.Stories.Single(story => story.Id == last).Dependencies.Select(dependency => dependency.DependsOnStoryId));
            project.RemoveStory(middle, false, DateTimeOffset.UtcNow);
            await CommitAsync(scope);
        }

        Assert.Equal(0, await CountRowsAsync(factory, DependencyRowsOfAStory, middle));
    }

    [Fact]
    public async Task AnOldPodDeletingAStoryTakesItsDependencies()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = await SaveNewProjectAsync(factory);
        var deleted = saved.Stories[1].Id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            project.SetStoryDependencies(deleted, [saved.Stories[0].Id], Walter, DateTimeOffset.UtcNow);
            project.SetStoryDependencies(saved.Stories[2].Id, [deleted], Walter, DateTimeOffset.UtcNow);
            await CommitAsync(scope);
        }

        Assert.Equal(2, await CountRowsAsync(factory, DependencyRowsOfAStory, deleted));
        // Lo que hace un pod viejo durante el rollout: borra la actividad y la historia sin conocer la tabla.
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory, $"DELETE FROM projects.project_story_activities WHERE story_id = '{deleted}'");
        await ProjectsQuotationSeed.ExecuteSqlAsync(factory, $"DELETE FROM projects.project_stories WHERE id = '{deleted}'");

        Assert.Equal(0, await CountRowsAsync(factory, DependencyRowsOfAStory, deleted));
    }

    [Fact]
    public async Task ConcurrentDependencyChangesAre412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = await SaveNewProjectAsync(factory);
        Guid removable;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            removable = project.AddStory("Se borra", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow).Id;
            await CommitAsync(scope);
        }

        // La fila entra por SQL entre la lectura y el guardado. Con dos guardados del agregado chocaría antes el ordinal de la actividad de
        // la misma historia, y la traducción de la llave primaria quedaría sin ejercitar.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            project.SetStoryDependencies(saved.Stories[1].Id, [saved.Stories[0].Id], Walter, DateTimeOffset.UtcNow);
            await ProjectsQuotationSeed.ExecuteSqlAsync(
                factory,
                $"""
                INSERT INTO projects.project_story_dependencies (story_id, depends_on_story_id, tenant_id)
                VALUES ('{saved.Stories[1].Id}', '{saved.Stories[0].Id}', '{Tenant}')
                """);

            var twice = await Assert.ThrowsAsync<RequestConcurrencyException>(() => CommitAsync(scope));

            Assert.Equal("concurrency.conflict", twice.Code);
        }

        await using var third = factory.Services.CreateAsyncScope();
        await using var fourth = factory.Services.CreateAsyncScope();
        var deleting = await LoadAsync(third, saved.Id);
        var depending = await LoadAsync(fourth, saved.Id);
        deleting.RemoveStory(removable, false, DateTimeOffset.UtcNow);
        depending.SetStoryDependencies(saved.Stories[2].Id, [removable], Walter, DateTimeOffset.UtcNow);
        await CommitAsync(third);

        var gone = await Assert.ThrowsAsync<RequestConcurrencyException>(() => CommitAsync(fourth));

        Assert.Equal("concurrency.conflict", gone.Code);
    }

    private static readonly DateTimeOffset BaselineSetAt = new(2026, 12, 25, 15, 30, 0, TimeSpan.Zero);

    /// <summary>Un proyecto guardado cuya primera historia va del 1 al 5 de marzo de 2027.</summary>
    private static async Task<Project> SaveScheduledProjectAsync(QepApiFactory factory)
    {
        var saved = await SaveNewProjectAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await LoadAsync(scope, saved.Id);
        project.RescheduleStories(
            [new StoryScheduleChange(saved.Stories[0].Id, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 5))],
            Walter,
            DateTimeOffset.UtcNow);
        await CommitAsync(scope);
        return saved;
    }

    private static async Task SetBaselineAsync(QepApiFactory factory, Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await LoadAsync(scope, projectId);
        project.SetScheduleBaseline(Walter, BaselineSetAt);
        await CommitAsync(scope);
    }

    [Fact]
    public async Task TheBaselineRoundTrips()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = await SaveScheduledProjectAsync(factory);

        await SetBaselineAsync(factory, saved.Id);

        await using var read = factory.Services.CreateAsyncScope();
        var found = await LoadAsync(read, saved.Id);
        Assert.Equal(new ScheduleBaseline(BaselineSetAt, Walter, new DateOnly(2027, 3, 5)), found.ScheduleBaseline);
        var story = found.Stories.Single(value => value.Id == saved.Stories[0].Id);
        Assert.Equal(new DateOnly(2027, 3, 1), story.BaselineStartDate);
        Assert.Equal(new DateOnly(2027, 3, 5), story.BaselineDueDate);
    }

    [Fact]
    public async Task AStoryWrittenByAnOldPodHasNoBaseline()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = await SaveScheduledProjectAsync(factory);
        await SetBaselineAsync(factory, saved.Id);
        var inserted = Guid.CreateVersion7();
        // Lo que hace un pod viejo durante el rollout: inserta la historia sin conocer las columnas.
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories
                (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{inserted}', '{Tenant}', '{saved.Id}', 99, 'De un pod viejo', 'ToDo', true, 0, now(), now())
            """);

        await using var read = factory.Services.CreateAsyncScope();
        var found = await LoadAsync(read, saved.Id);
        var story = found.Stories.Single(value => value.Id == inserted);
        Assert.Null(story.BaselineStartDate);
        Assert.Null(story.BaselineDueDate);
        Assert.Equal(new DateOnly(2027, 3, 5), found.ScheduleBaseline?.EndsOn);
    }

    [Fact]
    public async Task TwoBaselinesAtOnceAre412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = await SaveScheduledProjectAsync(factory);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstProject = await LoadAsync(first, saved.Id);
        var secondProject = await LoadAsync(second, saved.Id);
        firstProject.SetScheduleBaseline(Walter, BaselineSetAt);
        secondProject.SetScheduleBaseline(Responsible, BaselineSetAt.AddMinutes(1));
        await CommitAsync(first);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => CommitAsync(second));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }

    [Fact]
    public async Task TheStoryCounterSurvivesADeletion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, saved);
        Guid addedId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            var added = project.AddStory("Integración con la pasarela de pagos", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow);
            addedId = added.Id;
            Assert.Equal("HU-5", added.Key);
            project.EditStory(
                added.Id,
                null,
                new StoryEdit(added.Title, null, null, null, null, [new AcceptanceCriterionInput(null, "Cobro de prueba aprobado", false)]),
                Walter,
                DateTimeOffset.UtcNow);
            await CommitAsync(scope);
        }

        Assert.Equal(2, await CountRowsAsync(factory, ActivityRowsOfAStory, addedId));
        Assert.Equal(1, await CountRowsAsync(factory, CriteriaRowsOfAStory, addedId));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            project.RemoveStory(addedId, false, DateTimeOffset.UtcNow);
            await CommitAsync(scope);
        }

        Assert.Equal(0, await CountRowsAsync(factory, ActivityRowsOfAStory, addedId));
        Assert.Equal(0, await CountRowsAsync(factory, CriteriaRowsOfAStory, addedId));
        Assert.Equal(0, await CountRowsAsync(factory, StoryRows, addedId));
        Assert.Equal(1, await CountRowsAsync(factory, ActivityRowsOfAStory, saved.Stories[0].Id));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await LoadAsync(scope, saved.Id);
            Assert.Equal(5, project.LastStoryNumber);
            Assert.Equal(4, project.Stories.Count);
            var next = project.AddStory("Otra historia", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow);
            await CommitAsync(scope);
            Assert.Equal("HU-6", next.Key);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var found = await LoadAsync(read, saved.Id);
        Assert.Equal(6, found.LastStoryNumber);
        Assert.Equal([1, 2, 3, 4, 6], found.Stories.Select(story => story.Number).Order());
    }

    [Fact]
    public async Task ARowWrittenByAnOldPodStillGetsTheNextKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, saved);
        // Lo que deja un pod viejo durante el rollout: crea el proyecto sin conocer la columna y ésta queda en su default.
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory, $"UPDATE projects.projects SET last_story_number = 0 WHERE id = '{saved.Id}'");

        await using var scope = factory.Services.CreateAsyncScope();
        var project = await LoadAsync(scope, saved.Id);
        Assert.Equal(0, project.LastStoryNumber);
        var added = project.AddStory("Integración con la pasarela de pagos", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow);
        await CommitAsync(scope);

        Assert.Equal("HU-5", added.Key);
        await using var read = factory.Services.CreateAsyncScope();
        Assert.Equal(5, (await LoadAsync(read, saved.Id)).LastStoryNumber);
    }

    [Fact]
    public async Task TwoConcurrentAdditionsAre412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, saved);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstProject = await LoadAsync(first, saved.Id);
        var secondProject = await LoadAsync(second, saved.Id);
        firstProject.AddStory("Primera alta", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow);
        secondProject.AddStory("Segunda alta", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow);
        await CommitAsync(first);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => CommitAsync(second));

        Assert.Equal("concurrency.conflict", conflict.Code);
        await using var read = factory.Services.CreateAsyncScope();
        var found = await LoadAsync(read, saved.Id);
        Assert.Equal(5, found.Stories.Count);
        Assert.Equal(2, found.Version);
    }

    /// <summary>Deja pasar la lectura de la actividad de la historia que la unidad de trabajo hace antes de borrarla y, justo después,
    /// corre <see cref="AfterRead"/>: ahí otra petición inserta su fila de actividad, la carrera entre el SELECT y el DELETE.</summary>
    private sealed class ActivityReadInterceptor : DbCommandInterceptor
    {
        public Func<Task>? AfterRead { get; set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (AfterRead is { } hook && command.CommandText.Contains("SELECT", StringComparison.Ordinal) && command.CommandText.Contains("project_story_activities", StringComparison.Ordinal))
            {
                AfterRead = null;
                await hook();
            }

            return result;
        }
    }

    [Fact]
    public async Task DeletingAStoryWhoseActivityGrewMeanwhileIs412()
    {
        var interceptor = new ActivityReadInterceptor();
        var (database, factory) = await OpenAsync(
            configureServices: services => services.ConfigureDbContext<ProjectsDbContext>(options => options.AddInterceptors(interceptor)));
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        Guid addedId;
        await using (var add = factory.Services.CreateAsyncScope())
        {
            await SaveAsync(factory.Services, saved);
            var project = await LoadAsync(add, saved.Id);
            addedId = project.AddStory("Fuera del alcance", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow).Id;
            await CommitAsync(add);
        }

        await using var second = factory.Services.CreateAsyncScope();
        var secondProject = await LoadAsync(second, saved.Id);
        secondProject.RemoveStory(addedId, false, DateTimeOffset.UtcNow);
        // Otra petición mueve la misma historia y confirma entre la lectura de su actividad y el borrado.
        interceptor.AfterRead = () => ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_story_activities (id, tenant_id, project_id, story_id, ordinal, kind, occurred_at, actor_member_id, from_column, to_column)
            VALUES ('{Guid.CreateVersion7()}', '{Tenant}', '{saved.Id}', '{addedId}', 99, 'Moved', now(), '{Walter}', 'ToDo', 'InProgress')
            """);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => CommitAsync(second));

        Assert.Equal("concurrency.conflict", conflict.Code);
        Assert.Equal(1, await CountRowsAsync(factory, StoryRows, addedId));
    }
}
