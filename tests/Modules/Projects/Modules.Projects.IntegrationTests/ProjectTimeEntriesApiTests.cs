using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-20 (cronómetro y registro de tiempo), paso 11: las cuatro rutas del registro de tiempo. Los esperados son los literales
/// del seed de <see cref="ProjectsQuotationSeed"/> («Walter Trabajador», «Lina Líder», HU-1) y del reloj fijo: a las 04:30 UTC del 20 de
/// diciembre en Bogotá todavía es el 19 a las 23:30, así que «hoy» del tenant es el 19.</summary>
public sealed class ProjectTimeEntriesApiTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 4, 30, 0, TimeSpan.Zero);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory, MutableTenantClock Clock)> OpenWithClockAsync()
    {
        var clock = new MutableTenantClock(T0);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        return (database, factory, clock);
    }

    private static string EntriesUrl(OpenedBoard opened, string key) => $"{opened.StoryUrl(key)}/time-entries";

    private static string EntryUrl(OpenedBoard opened, string key, Guid entryId) => $"{EntriesUrl(opened, key)}/{entryId}";

    private static object Body(string date, int minutes, string? note = null) => new { date, minutes, note };

    /// <summary>Registra a mano por la ruta real y devuelve el id del primer registro de la lista nueva (el más nuevo por fecha).</summary>
    private static async Task<Guid> LogAsync(HttpClient client, OpenedBoard opened, string key, string date, int minutes, string? note = null)
    {
        using var response = await LogTimeAsync(client, opened, key, Body(date, minutes, note));
        var list = await JsonOfAsync(response, HttpStatusCode.Created);
        return list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("date").GetString() == date && item.GetProperty("minutes").GetInt32() == minutes)
            .GetProperty("id").GetGuid();
    }

    private static List<bool> CanEditOf(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("canEdit").GetBoolean())];

    [Fact]
    public async Task LoggingTimeByHandReturnsTheListWithTotal()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var response = await LogTimeAsync(
            walter, opened, "HU-1", Body("2026-12-19", 90, "Taller con el cliente"), "projects_time_entry_create.json");

        var list = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.EndsWith(EntriesUrl(opened, "HU-1"), response.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(opened.Setup.Members.Worker.MembershipId, item.GetProperty("memberId").GetGuid());
        Assert.Equal("Walter Trabajador", item.GetProperty("memberName").GetString());
        Assert.Equal("2026-12-19", item.GetProperty("date").GetString());
        Assert.Equal(90, item.GetProperty("minutes").GetInt32());
        Assert.Equal("Taller con el cliente", item.GetProperty("note").GetString());
        Assert.Equal("Manual", item.GetProperty("source").GetString());
        Assert.True(item.GetProperty("canEdit").GetBoolean());
        Assert.Equal(90, list.GetProperty("totalMinutes").GetInt32());
        var board = await opened.GetBoardAsync(walter);
        Assert.Equal(
            90,
            board.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("key").GetString() == "HU-1").GetProperty("loggedMinutes").GetInt32());
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.created"));
    }

    [Fact]
    public async Task TheListResolvesNamesAndCanEditPerCaller()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateWorkerClient(factory, opened.Setup.Members.Lead);
        using var reader = CreateReader(factory);
        await LogAsync(walter, opened, "HU-1", "2026-12-19", 90);
        await LogAsync(lina, opened, "HU-1", "2026-12-18", 30);

        using var asWalter = await SendAsync(walter, HttpMethod.Get, EntriesUrl(opened, "HU-1"), evidenceFile: "projects_time_entries_list.json");
        using var asReader = await SendAsync(reader, HttpMethod.Get, EntriesUrl(opened, "HU-1"));

        var list = await JsonOfAsync(asWalter);
        Assert.Equal(
            ["Walter Trabajador", "Lina Líder"],
            list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("memberName").GetString()));
        Assert.Equal([true, false], CanEditOf(list));
        Assert.Equal(120, list.GetProperty("totalMinutes").GetInt32());
        var asReaderList = await JsonOfAsync(asReader);
        Assert.Equal([false, false], CanEditOf(asReaderList));
        Assert.Equal(120, asReaderList.GetProperty("totalMinutes").GetInt32());
    }

    [Fact]
    public async Task AFutureDateInTheTenantZoneIs422FutureDate()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        // 03:00 UTC del 20 es el 19 a las 22:00 en Bogotá: «hoy» del tenant es el 19, aunque en UTC ya sea el 20.
        clock.UtcNow = new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero);

        using var future = await LogTimeAsync(walter, opened, "HU-1", Body("2026-12-20", 30), "projects_time_entry_future_date.json");
        using var today = await LogTimeAsync(walter, opened, "HU-1", Body("2026-12-19", 30));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, future.StatusCode);
        var (code, errors) = await ProblemOfAsync(future);
        Assert.Equal("projects.time_entry.future_date", code);
        Assert.Equal(["date"], errors.Keys);
        Assert.Equal(HttpStatusCode.Created, today.StatusCode);
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.updated"));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.created"));
    }

    [Fact]
    public async Task InvalidMinutesOrNoteAre422WithTheirField()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var zero = await LogTimeAsync(walter, opened, "HU-1", Body("2026-12-19", 0), "projects_time_entry_invalid.json");
        using var tooMany = await LogTimeAsync(walter, opened, "HU-1", Body("2026-12-19", 1441));
        using var longNote = await LogTimeAsync(walter, opened, "HU-1", Body("2026-12-19", 30, new string('a', 501)));
        using var noDate = await LogTimeAsync(walter, opened, "HU-1", new { minutes = 30 });

        foreach (var (response, field) in new[] { (zero, "minutes"), (tooMany, "minutes"), (longNote, "note"), (noDate, "date") })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.Equal([field], errors.Keys);
        }

        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.created"));
    }

    [Fact]
    public async Task TheAuthorOrAManagerEditsAndDeletes()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var entryId = await LogAsync(walter, opened, "HU-1", "2026-12-19", 90, "Taller");

        using var edited = await SendAsync(
            walter, HttpMethod.Put, EntryUrl(opened, "HU-1", entryId), Body("2026-12-19", 120, "Taller"), "projects_time_entry_update.json");
        var afterEdit = await JsonOfAsync(edited);
        using var deleted = await SendAsync(
            lina, HttpMethod.Delete, EntryUrl(opened, "HU-1", entryId), evidenceFile: "projects_time_entry_delete.json");
        var afterDelete = await JsonOfAsync(deleted);

        Assert.Equal(120, Assert.Single(afterEdit.GetProperty("items").EnumerateArray()).GetProperty("minutes").GetInt32());
        Assert.Equal(120, afterEdit.GetProperty("totalMinutes").GetInt32());
        Assert.Empty(afterDelete.GetProperty("items").EnumerateArray());
        Assert.Equal(0, afterDelete.GetProperty("totalMinutes").GetInt32());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.time_entry.updated", entryId.ToString()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.time_entry.deleted", entryId.ToString()));
    }

    [Fact]
    public async Task ATimerEntryOver1440EditsItsNoteWithoutTouchingTheMinutes()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var started = await SendAsync(walter, HttpMethod.Post, StartTimerUrl(opened, "HU-1"));
        await JsonOfAsync(started);
        clock.UtcNow = T0.AddMinutes(1500);
        using var stopped = await SendAsync(walter, HttpMethod.Post, StopTimerUrl);
        var stop = await JsonOfAsync(stopped);
        var entryId = stop.GetProperty("timeEntryId").GetGuid();
        Assert.Equal(1500, stop.GetProperty("minutes").GetInt32());
        Assert.Equal("2026-12-19", stop.GetProperty("date").GetString());

        using var noteOnly = await SendAsync(
            walter, HttpMethod.Put, EntryUrl(opened, "HU-1", entryId), Body("2026-12-19", 1500, "Taller largo con el cliente"),
            "projects_time_entry_update_timer_note.json");
        var list = await JsonOfAsync(noteOnly);
        using var over = await SendAsync(
            walter, HttpMethod.Put, EntryUrl(opened, "HU-1", entryId), Body("2026-12-19", 1501, "Taller largo con el cliente"),
            "projects_time_entry_update_timer_minutes_over.json");

        var entry = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(1500, entry.GetProperty("minutes").GetInt32());
        Assert.Equal("Taller largo con el cliente", entry.GetProperty("note").GetString());
        Assert.Equal("Timer", entry.GetProperty("source").GetString());
        Assert.True(entry.GetProperty("canEdit").GetBoolean());
        Assert.Equal(1500, list.GetProperty("totalMinutes").GetInt32());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.StatusCode);
        var (code, errors) = await ProblemOfAsync(over);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["minutes"], errors.Keys);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.time_entry.updated", entryId.ToString()));
    }

    [Fact]
    public async Task EditingSomeoneElsesEntryWithoutManageIs403NotOwner()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var ada = CreateWorkerClient(factory, opened.Setup.Members.Advisor);
        using var reader = CreateReader(factory);
        var entryId = await LogAsync(walter, opened, "HU-1", "2026-12-19", 90, "Taller");

        using var edit = await SendAsync(
            ada, HttpMethod.Put, EntryUrl(opened, "HU-1", entryId), Body("2026-12-19", 5), "projects_time_entry_not_owner.json");
        using var delete = await SendAsync(ada, HttpMethod.Delete, EntryUrl(opened, "HU-1", entryId));
        using var readerEdit = await SendAsync(reader, HttpMethod.Put, EntryUrl(opened, "HU-1", entryId), Body("2026-12-19", 5));

        foreach (var response in new[] { edit, delete })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("projects.time_entry.not_owner", (await ProblemOfAsync(response)).Code);
        }

        Assert.Equal(HttpStatusCode.Forbidden, readerEdit.StatusCode);
        using var list = await SendAsync(walter, HttpMethod.Get, EntriesUrl(opened, "HU-1"));
        Assert.Equal(90, (await JsonOfAsync(list)).GetProperty("totalMinutes").GetInt32());
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.updated"));
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.deleted"));
    }

    [Fact]
    public async Task AnEntryOfAnotherStoryOrUnknownIs404()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        var otherStoryEntry = await LogAsync(walter, opened, "HU-2", "2026-12-19", 30);

        using var wrongStory = await SendAsync(
            walter, HttpMethod.Put, EntryUrl(opened, "HU-1", otherStoryEntry), Body("2026-12-19", 5), "projects_time_entry_not_found.json");
        using var unknown = await SendAsync(walter, HttpMethod.Delete, EntryUrl(opened, "HU-1", Guid.CreateVersion7()));

        foreach (var response in new[] { wrongStory, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("projects.time_entry.not_found", (await ProblemOfAsync(response)).Code);
        }

        using var list = await SendAsync(walter, HttpMethod.Get, EntriesUrl(opened, "HU-2"));
        Assert.Equal(30, (await JsonOfAsync(list)).GetProperty("totalMinutes").GetInt32());
    }

    [Fact]
    public async Task OnAPausedProjectEveryTimeEntryWriteIs422Paused()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var entryId = await LogAsync(walter, opened, "HU-1", "2026-12-19", 90);
        using var paused = await SendAsync(lina, HttpMethod.Post, $"{opened.BoardUrl}/pause", ifMatch: "\"1\"");
        await JsonOfAsync(paused);

        using var create = await LogTimeAsync(walter, opened, "HU-1", Body("2026-12-19", 30), "projects_time_entry_create_paused.json");
        using var edit = await SendAsync(walter, HttpMethod.Put, EntryUrl(opened, "HU-1", entryId), Body("2026-12-19", 5));
        using var delete = await SendAsync(walter, HttpMethod.Delete, EntryUrl(opened, "HU-1", entryId));

        foreach (var response in new[] { create, edit, delete })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("projects.project.paused", (await ProblemOfAsync(response)).Code);
        }

        using var list = await SendAsync(walter, HttpMethod.Get, EntriesUrl(opened, "HU-1"));
        var body = await JsonOfAsync(list);
        Assert.Equal([false], CanEditOf(body));
        Assert.Equal(90, body.GetProperty("totalMinutes").GetInt32());
    }
}
