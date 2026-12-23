using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda y lee del tiempo (spec 2026-12-20, rebanada 7): la suma agrupada del tablero, la lista, la proyección del
/// cronómetro, la sonda real de <c>has_time</c> y las dos carreras que la base cierra (el índice único del cronómetro y la FK de la
/// historia). Cada escritura va en su propio scope, como las peticiones reales.</summary>
public sealed class ProjectTimePersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000b4");
    private static readonly Guid ServiceTypeA = Guid.Parse("01900000-0000-7000-8000-000000000e01");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static async Task<Project> SaveNewProjectAsync(QepApiFactory factory, string name = "Portal de pacientes")
    {
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."), name);
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static async Task LogAsync(QepApiFactory factory, Project project, int storyIndex, DateOnly date, int minutes)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var entry = project.LogTime(project.Stories[storyIndex].Id, Walter, new TimeEntryValues(date, minutes, null), Today, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task StartTimerAsync(QepApiFactory factory, Project project, int storyIndex, Guid memberId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var timer = project.StartTimer(project.Stories[storyIndex].Id, memberId, Now);
        scope.ServiceProvider.GetRequiredService<IStoryTimerRepository>().Add(timer);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheBoardSumIsOneQueryPerProjectAndIgnoresOtherProjects()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var other = await SaveNewProjectAsync(factory, "Otro proyecto");
        await LogAsync(factory, project, 0, new DateOnly(2026, 12, 19), 30);
        await LogAsync(factory, project, 0, new DateOnly(2026, 12, 20), 45);
        await LogAsync(factory, project, 1, new DateOnly(2026, 12, 20), 20);
        await LogAsync(factory, other, 0, new DateOnly(2026, 12, 20), 99);

        await using var scope = factory.Services.CreateAsyncScope();
        var sums = await scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>()
            .SumMinutesByStoryAsync(Tenant, project.Id, TestContext.Current.CancellationToken);

        Assert.Equal(2, sums.Count);
        Assert.Equal(75, sums[project.Stories[0].Id]);
        Assert.Equal(20, sums[project.Stories[1].Id]);
        Assert.False(sums.ContainsKey(project.Stories[2].Id));
        var otherTenant = await scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>()
            .SumMinutesByStoryAsync(Guid.Parse(OtherTenantId), project.Id, TestContext.Current.CancellationToken);
        Assert.Empty(otherTenant);
    }

    [Fact]
    public async Task TheListIsNewestFirstAndScopedToTheStory()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await LogAsync(factory, project, 0, new DateOnly(2026, 12, 18), 10);
        await LogAsync(factory, project, 0, new DateOnly(2026, 12, 19), 20);
        await LogAsync(factory, project, 0, new DateOnly(2026, 12, 19), 30);
        await LogAsync(factory, project, 1, new DateOnly(2026, 12, 20), 99);

        await using var scope = factory.Services.CreateAsyncScope();
        var list = await scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>()
            .ListByStoryAsync(Tenant, project.Stories[0].Id, TestContext.Current.CancellationToken);

        Assert.Equal([30, 20, 10], list.Select(entry => entry.Minutes));
        Assert.Equal(
            [new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 18)],
            list.Select(entry => entry.Date));
    }

    [Fact]
    public async Task TheRunningTimerRowCarriesProjectNameStoryNumberAndTitle()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await StartTimerAsync(factory, project, 0, Walter);

        await using var scope = factory.Services.CreateAsyncScope();
        var timers = scope.ServiceProvider.GetRequiredService<IStoryTimerRepository>();
        var row = await timers.FindRunningRowAsync(Tenant, Walter, TestContext.Current.CancellationToken);

        Assert.Equal(
            new RunningTimerRow(project.Id, "Portal de pacientes", project.Stories[0].Id, 1, "Talleres con el cliente", Now),
            row);
        Assert.Null(await timers.FindRunningRowAsync(Tenant, Lina, TestContext.Current.CancellationToken));
        Assert.Null(await timers.FindRunningRowAsync(Guid.Parse(OtherTenantId), Walter, TestContext.Current.CancellationToken));
        var tracked = await timers.FindRunningAsync(Tenant, Walter, TestContext.Current.CancellationToken);
        Assert.Equal(project.Stories[0].Id, tracked?.StoryId);
    }

    [Fact]
    public async Task TheTimeProbeSeesEntriesAndRunningTimers()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await LogAsync(factory, project, 1, new DateOnly(2026, 12, 20), 15);
        await StartTimerAsync(factory, project, 2, Walter);

        await using var scope = factory.Services.CreateAsyncScope();
        var probe = scope.ServiceProvider.GetRequiredService<IProjectStoryTimeProbe>();
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.False(await probe.HasTimeAsync(Tenant, project.Stories[0].Id, cancellationToken));
        Assert.True(await probe.HasTimeAsync(Tenant, project.Stories[1].Id, cancellationToken));
        Assert.True(await probe.HasTimeAsync(Tenant, project.Stories[2].Id, cancellationToken));
        Assert.False(await probe.HasTimeAsync(Guid.Parse(OtherTenantId), project.Stories[1].Id, cancellationToken));
    }

    [Fact]
    public async Task ASecondTimerOfTheSamePersonIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        first.ServiceProvider.GetRequiredService<IStoryTimerRepository>().Add(project.StartTimer(project.Stories[0].Id, Walter, Now));
        second.ServiceProvider.GetRequiredService<IStoryTimerRepository>().Add(project.StartTimer(project.Stories[1].Id, Walter, Now));
        await first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }

    [Fact]
    public async Task DeletingAStoryThatGotAnEntryMeanwhileIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = await SaveNewProjectAsync(factory);
        Guid addedId;
        await using (var add = factory.Services.CreateAsyncScope())
        {
            var loaded = await LoadAsync(add, saved.Id);
            addedId = loaded.AddStory("Fuera del alcance", null, ServiceTypeA, Walter, DateTimeOffset.UtcNow).Id;
            await add.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var remover = factory.Services.CreateAsyncScope();
        var removing = await LoadAsync(remover, saved.Id);
        await using (var writer = factory.Services.CreateAsyncScope())
        {
            var other = await LoadAsync(writer, saved.Id);
            writer.ServiceProvider.GetRequiredService<ITimeEntryRepository>()
                .Add(other.LogTime(addedId, Walter, new TimeEntryValues(Today, 30, null), Today, DateTimeOffset.UtcNow));
            await writer.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        removing.RemoveStory(addedId, false, DateTimeOffset.UtcNow);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => remover.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }

    private static async Task<Project> LoadAsync(AsyncServiceScope scope, Guid projectId)
    {
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, projectId, TestContext.Current.CancellationToken);
        Assert.NotNull(project);
        return project;
    }
}
