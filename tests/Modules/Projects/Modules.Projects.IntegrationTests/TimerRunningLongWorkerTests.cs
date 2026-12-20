using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.TimerRunningLongStoreTests;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// Spec 2026-12-20 §6, tarea 6 (rebanada 8): the job of the timer that has been running 8 hours. Own host with the workers off: the test builds
/// the worker and calls <c>RunOnceAsync</c> with the instant it wants, so «8 hours later» is an argument and not a wait (CA-4). Every test
/// reads the payload of the outbox event and not only the count.
/// </summary>
public sealed class TimerRunningLongWorkerTests
{
    private const string TimerEvent = "projects.timer.running-long.v1";

    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Other = Guid.Parse(OtherTenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000b4");
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private static Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenHostAsync() =>
        OpenAsync(configureServices: RemoveTenantDeletionWorker);

    private static Task<int> RunAsync(QepApiFactory factory, DateTimeOffset now) =>
        ActivatorUtilities.CreateInstance<ProjectsTimerRunningLongWorker>(factory.Services).RunOnceAsync(now, TestContext.Current.CancellationToken);

    private static async Task<IReadOnlyList<JsonElement>> EventsAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = @name ORDER BY occurred_at, id", connection);
        command.Parameters.AddWithValue("name", TimerEvent);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var events = new List<JsonElement>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            events.Add(JsonDocument.Parse(reader.GetString(0)).RootElement.Clone());
        }

        return events;
    }

    private static async Task<bool> IsNotifiedAsync(QepApiFactory factory, Guid timerId)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM projects.project_story_timers WHERE id = @id AND running_long_notified_at IS NOT NULL", connection);
        command.Parameters.AddWithValue("id", timerId);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))! == 1;
    }

    [Fact]
    public async Task ATimerOfEightHoursAlertsItsOwnerAndKeepsRunning()
    {
        var (database, factory) = await OpenHostAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        var timerId = await StartTimerAsync(factory, project, 1, Walter, T0);

        Assert.Equal(1, await RunAsync(factory, T0.AddHours(8)));

        var payload = Assert.Single(await EventsAsync(factory));
        Assert.Equal(Tenant, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(timerId, payload.GetProperty("timerId").GetGuid());
        Assert.Equal(Walter, payload.GetProperty("memberId").GetGuid());
        Assert.Equal(project.Id, payload.GetProperty("projectId").GetGuid());
        Assert.Equal(project.Stories[1].Id, payload.GetProperty("storyId").GetGuid());
        Assert.Equal(project.Stories[1].Key, payload.GetProperty("storyKey").GetString());
        Assert.Equal(T0, payload.GetProperty("startedAt").GetDateTimeOffset());
        await using var scope = factory.Services.CreateAsyncScope();
        var running = await scope.ServiceProvider.GetRequiredService<IStoryTimerRepository>()
            .FindRunningAsync(Tenant, Walter, TestContext.Current.CancellationToken);
        Assert.NotNull(running);
        Assert.Equal(timerId, running.Id);
        Assert.Equal(T0, running.StartedAt);
    }

    [Fact]
    public async Task ASecondPassDoesNotRepeatTheAlert()
    {
        var (database, factory) = await OpenHostAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        await StartTimerAsync(factory, project, 0, Walter, T0);

        Assert.Equal(1, await RunAsync(factory, T0.AddHours(8)));
        Assert.Equal(0, await RunAsync(factory, T0.AddHours(9)));

        var payload = Assert.Single(await EventsAsync(factory));
        Assert.Equal(Walter, payload.GetProperty("memberId").GetGuid());
    }

    [Fact]
    public async Task ATimerOfSevenHoursFiftyNineMinutesDoesNotAlert()
    {
        var (database, factory) = await OpenHostAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        var timerId = await StartTimerAsync(factory, project, 0, Walter, T0);

        Assert.Equal(0, await RunAsync(factory, T0.AddHours(7).AddMinutes(59)));
        Assert.Empty(await EventsAsync(factory));
        Assert.False(await IsNotifiedAsync(factory, timerId));

        Assert.Equal(1, await RunAsync(factory, T0.AddHours(8)));
        Assert.Equal(timerId, Assert.Single(await EventsAsync(factory)).GetProperty("timerId").GetGuid());
    }

    [Fact]
    public async Task StoppingAnAlertedTimerLogsItsTimeAndANewTimerAlertsAgain()
    {
        var (database, factory) = await OpenHostAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        var first = await StartTimerAsync(factory, project, 0, Walter, T0);
        Assert.Equal(1, await RunAsync(factory, T0.AddHours(8)));

        // The persona stops it ten minutes later: the alert did not stop it, and the record has the real minutes.
        var stoppedAt = T0.AddHours(8).AddMinutes(10);
        TimeEntry entry;
        await using (var stop = factory.Services.CreateAsyncScope())
        {
            var timers = stop.ServiceProvider.GetRequiredService<IStoryTimerRepository>();
            var running = await timers.FindRunningAsync(Tenant, Walter, TestContext.Current.CancellationToken);
            Assert.NotNull(running);
            Assert.Equal(first, running.Id);
            entry = running.Stop(stoppedAt, DateOnly.FromDateTime(T0.UtcDateTime));
            stop.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
            timers.Remove(running);
            await stop.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(490, entry.Minutes);
        var t1 = T0.AddDays(1);
        var second = await StartTimerAsync(factory, project, 0, Walter, t1);

        Assert.Equal(1, await RunAsync(factory, t1.AddHours(8)));

        var events = await EventsAsync(factory);
        Assert.Equal(2, events.Count);
        Assert.Equal(
            new[] { first, second }.Order(),
            events.Select(payload => payload.GetProperty("timerId").GetGuid()).Order());
    }

    [Fact]
    public async Task ATenantBeingDeletedGetsNoAlert()
    {
        var (database, factory) = await OpenHostAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveProjectAsync(factory, Tenant);
        var timerId = await StartTimerAsync(factory, project, 0, Walter, T0);
        await RequestTenantDeletionAsync(factory, Tenant);

        Assert.Equal(0, await RunAsync(factory, T0.AddHours(8)));

        Assert.Empty(await EventsAsync(factory));
        Assert.False(await IsNotifiedAsync(factory, timerId));
    }

    [Fact]
    public async Task EachTenantsTimerIsAlertedInItsOwnTenant()
    {
        var (database, factory) = await OpenHostAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var project = await SaveProjectAsync(factory, Tenant);
        var foreign = await SaveProjectAsync(factory, Other);
        await StartTimerAsync(factory, project, 0, Walter, T0);
        await StartTimerAsync(factory, foreign, 0, Lina, T0);

        Assert.Equal(2, await RunAsync(factory, T0.AddHours(8)));

        var events = await EventsAsync(factory);
        Assert.Equal(2, events.Count);
        Assert.Equal(
            new[] { (Tenant, Walter), (Other, Lina) }.Order(),
            events.Select(payload => (payload.GetProperty("tenantId").GetGuid(), payload.GetProperty("memberId").GetGuid())).Order());
    }
}
