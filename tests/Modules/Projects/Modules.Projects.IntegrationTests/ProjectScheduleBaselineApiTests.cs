using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-25 (tarjeta 788), paso 5: <c>POST …/schedule/baseline</c> y los campos nuevos del <c>GET …/schedule</c> por HTTP. Los
/// esperados son literales del seed de <see cref="ProjectsQuotationSeed"/> (país <c>CO</c>) y del contrato.</summary>
public sealed class ProjectScheduleBaselineApiTests
{
    private const string AuditAction = "projects.project.baseline_set";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static string[] NamesOf(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];

    private static string ScheduleUrl(OpenedBoard opened) => $"{opened.BoardUrl}/schedule";

    private static string BaselineUrl(OpenedBoard opened) => $"{ScheduleUrl(opened)}/baseline";

    private static async Task<JsonElement> GetScheduleAsync(HttpClient client, OpenedBoard opened)
    {
        using var response = await SendAsync(client, HttpMethod.Get, ScheduleUrl(opened));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> SaveDatesAsync(
        HttpClient client, OpenedBoard opened, string startDate, string dueDate, long version)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Put,
            ScheduleUrl(opened),
            new { changes = new[] { new { storyId = opened.Stories["HU-1"], startDate, dueDate } } },
            ifMatch: $"\"{version}\"");
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> SetBaselineAsync(HttpClient client, OpenedBoard opened, long version)
    {
        using var response = await SendAsync(client, HttpMethod.Post, BaselineUrl(opened), ifMatch: $"\"{version}\"");
        return await JsonOfAsync(response);
    }

    private static JsonElement StoryOf(JsonElement schedule, string key) =>
        schedule.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("key").GetString() == key);

    [Fact]
    public async Task TheBaselineIsSetShownAndAudited()
    {
        var clock = new MutableTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await SaveDatesAsync(lina, opened, "2026-12-21", "2026-12-24", 1);

        using var response = await SendAsync(
            lina, HttpMethod.Post, BaselineUrl(opened), evidenceFile: "projects_schedule_baseline_set.json", ifMatch: "\"2\"");
        var schedule = await JsonOfAsync(response);

        Assert.Equal(3, schedule.GetProperty("version").GetInt64());
        var baseline = schedule.GetProperty("baseline");
        Assert.Equal("2026-12-24", baseline.GetProperty("endsOn").GetString());
        Assert.Equal(["setAt", "setByName", "endsOn"], NamesOf(baseline));
        Assert.Equal(0, schedule.GetProperty("delayBusinessDays").GetInt32());
        Assert.Equal(schedule.GetRawText(), (await GetScheduleAsync(lina, opened)).GetRawText());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, AuditAction, opened.ProjectId.ToString()));

        // Una historia creada después no tiene línea base.
        using var created = await SendAsync(
            lina,
            HttpMethod.Post,
            opened.StoriesUrl,
            new { title = "Historia nueva", serviceTypeId = opened.DevelopmentType },
            ifMatch: "\"3\"");
        await JsonOfAsync(created, HttpStatusCode.Created);
        var added = StoryOf(await GetScheduleAsync(lina, opened), "HU-5");
        Assert.Equal(JsonValueKind.Null, added.GetProperty("baselineStartDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, added.GetProperty("baselineDueDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, added.GetProperty("delayBusinessDays").ValueKind);
    }

    [Fact]
    public async Task TheDelaySkipsTheHolidayAndHasSign()
    {
        var clock = new MutableTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await SaveDatesAsync(lina, opened, "2026-12-21", "2026-12-24", 1);
        await SetBaselineAsync(lina, opened, 2);

        // El 25 es festivo y el 26 y 27, fin de semana: del 24 al 28 hay un día hábil.
        var late = await SaveDatesAsync(lina, opened, "2026-12-21", "2026-12-28", 3);
        var early = await SaveDatesAsync(lina, opened, "2026-12-21", "2026-12-23", 4);

        Assert.Equal(1, StoryOf(late, "HU-1").GetProperty("delayBusinessDays").GetInt32());
        Assert.Equal(1, late.GetProperty("delayBusinessDays").GetInt32());
        Assert.Equal(-1, StoryOf(early, "HU-1").GetProperty("delayBusinessDays").GetInt32());
        Assert.Equal(-1, early.GetProperty("delayBusinessDays").GetInt32());
    }

    /// <summary>Tarjeta 924: las cuatro rutas que responden el cronograma traen los conteos de criterios y el fin de las historias.</summary>
    [Fact]
    public async Task EveryScheduleResponseCarriesTheCriteriaCountsAndTheStoriesEnd()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var edited = await SendAsync(
            walter,
            HttpMethod.Put,
            opened.StoryUrl("HU-1"),
            new
            {
                title = "Talleres con el cliente",
                epicId = opened.Epics["Descubrimiento"],
                criteria = new object[]
                {
                    new { text = "Agenda enviada al cliente", done = true },
                    new { text = "Acta firmada", done = true },
                    new { text = "Alcance revisado", done = false },
                },
            },
            ifMatch: "\"1\"");
        await JsonOfAsync(edited);

        var saved = await SaveDatesAsync(lina, opened, "2027-03-01", "2027-03-05", 2);
        var baselined = await SetBaselineAsync(lina, opened, 3);
        using var dependencies = await SendAsync(
            lina,
            HttpMethod.Put,
            $"{opened.StoryUrl("HU-2")}/dependencies",
            new { dependsOnStoryIds = new[] { opened.Stories["HU-1"] } },
            ifMatch: "\"4\"");
        var dependent = await JsonOfAsync(dependencies);
        var read = await GetScheduleAsync(lina, opened);

        Assert.All(
            [saved, baselined, dependent, read],
            schedule =>
            {
                var first = StoryOf(schedule, "HU-1");
                Assert.Equal(2, first.GetProperty("criteriaDone").GetInt32());
                Assert.Equal(3, first.GetProperty("criteriaTotal").GetInt32());
                var second = StoryOf(schedule, "HU-2");
                Assert.Equal(0, second.GetProperty("criteriaDone").GetInt32());
                Assert.Equal(0, second.GetProperty("criteriaTotal").GetInt32());
                Assert.Equal("2027-03-05", schedule.GetProperty("storiesEndOn").GetString());
            });
    }

    [Fact]
    public async Task ReplacingItLeavesOneBaselineAndTwoAuditEntries()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await SaveDatesAsync(lina, opened, "2026-12-21", "2026-12-24", 1);
        await SetBaselineAsync(lina, opened, 2);
        await SaveDatesAsync(lina, opened, "2026-12-21", "2026-12-28", 3);

        var replaced = await SetBaselineAsync(lina, opened, 4);

        Assert.Equal(5, replaced.GetProperty("version").GetInt64());
        Assert.Equal("2026-12-28", replaced.GetProperty("baseline").GetProperty("endsOn").GetString());
        Assert.Equal("2026-12-28", StoryOf(replaced, "HU-1").GetProperty("baselineDueDate").GetString());
        Assert.Equal(0, replaced.GetProperty("delayBusinessDays").GetInt32());
        Assert.Equal(2, await CountAuditEntriesAsync(factory, AuditAction, opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task TheVersionThePauseAndTheEmptyScheduleAreChecked()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var empty = await SendAsync(lina, HttpMethod.Post, BaselineUrl(opened), ifMatch: "\"1\"");
        using var withoutVersion = await SendAsync(lina, HttpMethod.Post, BaselineUrl(opened));
        using var stale = await SendAsync(lina, HttpMethod.Post, BaselineUrl(opened), ifMatch: "\"9\"");
        using var pause = await SendAsync(lina, HttpMethod.Post, $"{opened.BoardUrl}/pause", ifMatch: "\"1\"");
        await JsonOfAsync(pause);
        using var paused = await SendAsync(lina, HttpMethod.Post, BaselineUrl(opened), ifMatch: "\"2\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        var (emptyCode, emptyErrors) = await ProblemOfAsync(empty);
        Assert.Equal("projects.schedule.nothing_scheduled", emptyCode);
        Assert.Empty(emptyErrors);
        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutVersion.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, paused.StatusCode);
        Assert.Equal("projects.project.paused", (await ProblemOfAsync(paused)).Code);
    }
}
