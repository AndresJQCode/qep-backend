using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-20 §2 (rebanada 8): la marca del cronómetro largo y los candidatos contra Postgres. La marca es la red entre dos
/// réplicas (y entre dos pasadas): un <c>UPDATE … WHERE running_long_notified_at IS NULL</c> que gana una sola vez. El instante es un
/// argumento, nunca una espera.</summary>
public sealed class TimerRunningLongStoreTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Other = Guid.Parse(OtherTenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000b4");
    private static readonly Guid Marta = Guid.Parse("01900000-0000-7000-8000-0000000000b5");
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    internal static async Task<Project> SaveProjectAsync(QepApiFactory factory, Guid tenant)
    {
        var project = ProjectPersistenceTests.NewProject(
            tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    internal static async Task<Guid> StartTimerAsync(QepApiFactory factory, Project project, int storyIndex, Guid memberId, DateTimeOffset startedAt)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var timer = project.StartTimer(project.Stories[storyIndex].Id, memberId, startedAt);
        scope.ServiceProvider.GetRequiredService<IStoryTimerRepository>().Add(timer);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return timer.Id;
    }

    private static async Task<DateTimeOffset?> NotifiedAtAsync(QepApiFactory factory, Guid timerId)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT running_long_notified_at FROM projects.project_story_timers WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", timerId);
        var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value is DateTime or DateTimeOffset ? new DateTimeOffset(Convert.ToDateTime(value, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero) : null;
    }

    // El registro sale de los datos reales del cronómetro sembrado, no de valores de relleno.
    private static RunningLongTimer TimerOf(Guid tenant, Project project, int storyIndex, Guid timerId, Guid memberId, DateTimeOffset startedAt) =>
        new(tenant, timerId, project.Id, project.Stories[storyIndex].Id, project.Stories[storyIndex].Number, memberId, startedAt);

    private static async Task<bool> MarkAsync(QepApiFactory factory, RunningLongTimer timer, DateTimeOffset now)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TimerRunningLongStore>()
            .TryMarkAsync(timer, now, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheMarkWinsOnceAndThenRefuses()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        var timerId = await StartTimerAsync(factory, project, 0, Walter, T0);
        var timer = TimerOf(Tenant, project, 0, timerId, Walter, T0);
        var now = T0.AddHours(8);

        Assert.True(await MarkAsync(factory, timer, now));
        Assert.False(await MarkAsync(factory, timer, now.AddHours(1)));

        Assert.Equal(now, await NotifiedAtAsync(factory, timerId));
    }

    [Fact]
    public async Task TheMarkRefusesATimerOfSevenHoursFiftyNineMinutes()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        var timerId = await StartTimerAsync(factory, project, 0, Walter, T0);

        Assert.False(await MarkAsync(factory, TimerOf(Tenant, project, 0, timerId, Walter, T0), T0.AddHours(7).AddMinutes(59)));

        Assert.Null(await NotifiedAtAsync(factory, timerId));
    }

    [Fact]
    public async Task TheMarkRefusesATimerStoppedAfterTheCandidateRead()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        await StartTimerAsync(factory, project, 0, Walter, T0);
        var now = T0.AddHours(8);
        RunningLongTimer candidate;
        await using (var read = factory.Services.CreateAsyncScope())
        {
            candidate = Assert.Single(await read.ServiceProvider.GetRequiredService<TimerRunningLongStore>()
                .ListCandidatesAsync(Tenant, now, 10, TestContext.Current.CancellationToken));
        }

        await using (var stop = factory.Services.CreateAsyncScope())
        {
            var timers = stop.ServiceProvider.GetRequiredService<IStoryTimerRepository>();
            var running = await timers.FindRunningAsync(Tenant, Walter, TestContext.Current.CancellationToken);
            Assert.NotNull(running);
            timers.Remove(running);
            await stop.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.False(await MarkAsync(factory, candidate, now));
    }

    [Fact]
    public async Task CandidatesAreScopedToTheTenantAndOldestFirst()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var project = await SaveProjectAsync(factory, Tenant);
        var foreign = await SaveProjectAsync(factory, Other);
        var newer = await StartTimerAsync(factory, project, 1, Lina, T0.AddMinutes(10));
        var older = await StartTimerAsync(factory, project, 0, Walter, T0);
        var marked = await StartTimerAsync(factory, project, 2, Marta, T0.AddMinutes(5));
        await StartTimerAsync(factory, foreign, 0, Walter, T0.AddMinutes(1));
        var now = T0.AddHours(9);
        Assert.True(await MarkAsync(factory, TimerOf(Tenant, project, 2, marked, Marta, T0.AddMinutes(5)), now));

        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<TimerRunningLongStore>();
        var candidates = await store.ListCandidatesAsync(Tenant, now, 10, TestContext.Current.CancellationToken);

        Assert.All(candidates, candidate => Assert.Equal(Tenant, candidate.TenantId));
        Assert.Equal([older, newer], candidates.Select(candidate => candidate.TimerId));
        Assert.Equal([Walter, Lina], candidates.Select(candidate => candidate.MemberId));
        Assert.Equal([project.Stories[0].Number, project.Stories[1].Number], candidates.Select(candidate => candidate.StoryNumber));
        Assert.All(candidates, candidate => Assert.Equal(project.Id, candidate.ProjectId));
        Assert.Equal(
            new[] { Tenant, Other }.Order(),
            (await store.ListTenantIdsAsync(now, TestContext.Current.CancellationToken)).Order());
        Assert.Single(await store.ListCandidatesAsync(Tenant, now, 1, TestContext.Current.CancellationToken));
    }
}
