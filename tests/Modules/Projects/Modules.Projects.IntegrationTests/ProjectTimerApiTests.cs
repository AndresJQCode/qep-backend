using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-20 (cronómetro y registro de tiempo), paso 10: las tres rutas del cronómetro. Los esperados son los literales del seed
/// de <see cref="ProjectsQuotationSeed"/> («Portal de pacientes», HU-1 «Talleres con el cliente», «Walter Trabajador») y del reloj fijo: a las
/// 04:30 UTC del 20 de diciembre en Bogotá todavía es el 19 a las 23:30, así que la fecha del registro es la local y no la de UTC.</summary>
public sealed class ProjectTimerApiTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 4, 30, 0, TimeSpan.Zero);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static string TimerUrl => $"{ProjectsUrl()}/timer";

    private static string StartUrl(OpenedBoard opened, string key) => $"{opened.StoryUrl(key)}/timer/start";

    private static string StopUrl => $"{ProjectsUrl()}/timer/stop";

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory, MutableTenantClock Clock)> OpenWithClockAsync()
    {
        var clock = new MutableTenantClock(T0);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        return (database, factory, clock);
    }

    [Fact]
    public async Task StartingATimerReturnsItAndGetTimerShowsIt()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var started = await SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-1"), evidenceFile: "projects_timer_start.json");
        using var current = await SendAsync(walter, HttpMethod.Get, TimerUrl, evidenceFile: "projects_timer_get.json");

        var body = await JsonOfAsync(started);
        Assert.Equal(opened.ProjectId, body.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", body.GetProperty("projectName").GetString());
        Assert.Equal(opened.Stories["HU-1"], body.GetProperty("storyId").GetGuid());
        Assert.Equal("HU-1", body.GetProperty("storyKey").GetString());
        Assert.Equal("Talleres con el cliente", body.GetProperty("storyTitle").GetString());
        Assert.Equal(T0, body.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal(body.GetRawText(), (await JsonOfAsync(current)).GetRawText());
        Assert.Equal(1, (await opened.GetBoardAsync(walter)).GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.timer.started"));
    }

    [Fact]
    public async Task WithoutATimerGetAndStopAre204()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var reader = CreateReader(factory);

        using var get = await SendAsync(walter, HttpMethod.Get, TimerUrl, evidenceFile: "projects_timer_get_none.json");
        using var stop = await SendAsync(walter, HttpMethod.Post, StopUrl, evidenceFile: "projects_timer_stop_none.json");
        using var readerGet = await SendAsync(reader, HttpMethod.Get, TimerUrl);
        using var readerStop = await SendAsync(reader, HttpMethod.Post, StopUrl);

        Assert.Equal(HttpStatusCode.NoContent, get.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, readerGet.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, readerStop.StatusCode);
    }

    [Fact]
    public async Task StartingOnAnotherStoryStopsThePreviousAndLogsIt()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var first = await SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-1"));
        await JsonOfAsync(first);
        clock.UtcNow = T0.AddMinutes(10);

        using var second = await SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-2"), evidenceFile: "projects_timer_start_switch.json");

        var body = await JsonOfAsync(second);
        Assert.Equal("HU-2", body.GetProperty("storyKey").GetString());
        Assert.Equal(T0.AddMinutes(10), body.GetProperty("startedAt").GetDateTimeOffset());
        using var entries = await SendAsync(walter, HttpMethod.Get, $"{opened.StoryUrl("HU-1")}/time-entries");
        var entry = Assert.Single((await JsonOfAsync(entries)).GetProperty("items").EnumerateArray());
        Assert.Equal("Timer", entry.GetProperty("source").GetString());
        Assert.Equal(10, entry.GetProperty("minutes").GetInt32());
        Assert.Equal("2026-12-19", entry.GetProperty("date").GetString());
        var board = await GetBoardAsync(walter, opened, "projects_board_my_running_timer.json");
        Assert.Equal(10, LoggedMinutesOf(board, "HU-1"));
        Assert.Equal(0, LoggedMinutesOf(board, "HU-2"));
        Assert.Equal(opened.Stories["HU-2"], board.GetProperty("myRunningTimer").GetProperty("storyId").GetGuid());
        using var current = await SendAsync(walter, HttpMethod.Get, TimerUrl);
        Assert.Equal("HU-2", (await JsonOfAsync(current)).GetProperty("storyKey").GetString());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.timer.stopped"));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.created"));
        Assert.Equal(2, await CountAuditEntriesByActionAsync(factory, "projects.timer.started"));
    }

    [Fact]
    public async Task StoppingCreatesAnEntryAndAddsToLoggedMinutes()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var started = await SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-1"));
        await JsonOfAsync(started);
        clock.UtcNow = T0.AddMinutes(25).AddSeconds(10);

        using var stopped = await SendAsync(walter, HttpMethod.Post, StopUrl, evidenceFile: "projects_timer_stop.json");

        var body = await JsonOfAsync(stopped);
        Assert.Equal(opened.ProjectId, body.GetProperty("projectId").GetGuid());
        Assert.Equal(opened.Stories["HU-1"], body.GetProperty("storyId").GetGuid());
        Assert.Equal(26, body.GetProperty("minutes").GetInt32());
        Assert.Equal("2026-12-19", body.GetProperty("date").GetString());
        Assert.Equal(26, body.GetProperty("storyLoggedMinutes").GetInt32());
        var board = await GetBoardAsync(walter, opened, "projects_board_logged_minutes.json");
        Assert.Equal(26, LoggedMinutesOf(board, "HU-1"));
        Assert.Equal(JsonValueKind.Null, board.GetProperty("myRunningTimer").ValueKind);
        using var current = await SendAsync(walter, HttpMethod.Get, TimerUrl);
        Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.timer.stopped"));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.created"));
    }

    [Fact]
    public async Task OnAPausedProjectStartingIs422PausedAndStoppingWorks()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var started = await SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-1"));
        await JsonOfAsync(started);
        using var paused = await SendAsync(lina, HttpMethod.Post, $"{opened.BoardUrl}/pause", ifMatch: "\"1\"");
        await JsonOfAsync(paused);
        clock.UtcNow = T0.AddMinutes(5);

        using var blocked = await SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-2"), evidenceFile: "projects_timer_start_paused.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        Assert.Equal("projects.project.paused", (await ProblemOfAsync(blocked)).Code);
        using var current = await SendAsync(walter, HttpMethod.Get, TimerUrl);
        Assert.Equal("HU-1", (await JsonOfAsync(current)).GetProperty("storyKey").GetString());

        using var stopped = await SendAsync(walter, HttpMethod.Post, StopUrl, evidenceFile: "projects_timer_stop_paused.json");
        var body = await JsonOfAsync(stopped);
        Assert.Equal(5, body.GetProperty("minutes").GetInt32());
        Assert.Equal(5, body.GetProperty("storyLoggedMinutes").GetInt32());
    }

    [Fact]
    public async Task TwoStartsAtOnceLeaveOneTimer()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        var results = await Task.WhenAll(
            SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-1")),
            SendAsync(walter, HttpMethod.Post, StartUrl(opened, "HU-2")));

        foreach (var result in results)
        {
            Assert.True(
                result.StatusCode is HttpStatusCode.OK or HttpStatusCode.PreconditionFailed,
                $"{(int)result.StatusCode}: {await BodyAsync(result)}");
            result.Dispose();
        }

        Assert.Contains(results, result => result.StatusCode == HttpStatusCode.OK);
        using var current = await SendAsync(walter, HttpMethod.Get, TimerUrl);
        await JsonOfAsync(current);
    }

    [Fact]
    public async Task AnotherTenantOrUnknownStoryIsRejected()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var otherTenant = await SendAsync(
            walter, HttpMethod.Post, $"{ProjectsUrl(OtherTenantId)}/{opened.ProjectId}/stories/{opened.Stories["HU-1"]}/timer/start");
        using var otherTenantStop = await SendAsync(walter, HttpMethod.Post, $"{ProjectsUrl(OtherTenantId)}/timer/stop");
        using var unknownStory = await SendAsync(
            walter, HttpMethod.Post, $"{opened.StoriesUrl}/{Guid.CreateVersion7()}/timer/start");

        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenantStop.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownStory.StatusCode);
        Assert.Equal("projects.story.not_found", (await ProblemOfAsync(unknownStory)).Code);
    }

    private static async Task<JsonElement> GetBoardAsync(HttpClient client, OpenedBoard opened, string evidenceFile)
    {
        using var response = await SendAsync(client, HttpMethod.Get, opened.BoardUrl, evidenceFile: evidenceFile);
        return await JsonOfAsync(response);
    }

    private static int LoggedMinutesOf(JsonElement board, string key) =>
        board.GetProperty("stories").EnumerateArray()
            .Single(story => story.GetProperty("key").GetString() == key)
            .GetProperty("loggedMinutes").GetInt32();
}
