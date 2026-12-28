using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-25 (tarjeta 784), paso 8: <c>PUT …/schedule</c> y <c>POST …/schedule/suggest</c> por HTTP. Los esperados son literales
/// del seed de <see cref="ProjectsQuotationSeed"/> (cuatro historias de 8 horas, HU-1 y HU-2 en una épica, HU-3 en otra y HU-4 sin épica; país
/// <c>CO</c>) y del contrato.</summary>
public sealed class ProjectScheduleChangesApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static string[] NamesOf(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];

    private static string ScheduleUrl(OpenedBoard opened) => $"{opened.BoardUrl}/schedule";

    private static string SuggestUrl(OpenedBoard opened) => $"{ScheduleUrl(opened)}/suggest";

    private static object Change(Guid storyId, string? startDate, string? dueDate) => new { storyId, startDate, dueDate };

    private static object Changes(params object[] changes) => new { changes };

    private static async Task<JsonElement> GetScheduleAsync(HttpClient client, OpenedBoard opened)
    {
        using var response = await SendAsync(client, HttpMethod.Get, ScheduleUrl(opened));
        return await JsonOfAsync(response);
    }

    /// <summary>Clave, inicio y fin de cada historia del cronograma.</summary>
    private static (string? Key, string? Start, string? Due)[] RowsOf(JsonElement schedule) =>
        [.. schedule.GetProperty("stories").EnumerateArray().Select(story => (
            story.GetProperty("key").GetString(),
            story.GetProperty("startDate").GetString(),
            story.GetProperty("dueDate").GetString()))];

    private static Task<int> AuditedAsync(QepApiFactory factory, OpenedBoard opened, string key) =>
        CountAuditEntriesAsync(factory, "projects.story.updated", opened.Stories[key].ToString());

    [Fact]
    public async Task SeveralDatesAreSavedAtOnceAndAudited()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina,
            HttpMethod.Put,
            ScheduleUrl(opened),
            Changes(
                Change(opened.Stories["HU-1"], "2027-03-01", "2027-03-05"),
                Change(opened.Stories["HU-4"], null, "2027-03-09")),
            evidenceFile: "projects_schedule_saved.json",
            ifMatch: "\"1\"");

        var saved = await JsonOfAsync(response);
        Assert.Equal(2, saved.GetProperty("version").GetInt64());
        Assert.Equal(
            [("HU-1", "2027-03-01", "2027-03-05"), ("HU-2", null, null), ("HU-3", null, null), ("HU-4", null, "2027-03-09")],
            RowsOf(saved));
        Assert.Equal(saved.GetRawText(), (await GetScheduleAsync(lina, opened)).GetRawText());
        Assert.Equal(1, await AuditedAsync(factory, opened, "HU-1"));
        Assert.Equal(1, await AuditedAsync(factory, opened, "HU-4"));
        Assert.Equal(0, await AuditedAsync(factory, opened, "HU-2"));
        using var detail = await SendAsync(lina, HttpMethod.Get, opened.StoryUrl("HU-1"));
        var latest = (await JsonOfAsync(detail)).GetProperty("activity")[0];
        Assert.Equal("Edited", latest.GetProperty("kind").GetString());
        Assert.Equal("Lina Líder", latest.GetProperty("actorName").GetString());
    }

    [Fact]
    public async Task AnInvalidChangeSavesNone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var good = Change(opened.Stories["HU-1"], "2027-03-01", "2027-03-05");

        async Task RejectAsync(object body, string field)
        {
            using var response = await SendAsync(lina, HttpMethod.Put, ScheduleUrl(opened), body, ifMatch: "\"1\"");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.Equal([field], errors.Keys);
        }

        await RejectAsync(Changes(good, Change(Guid.CreateVersion7(), "2027-03-01", null)), "changes[1].storyId");
        await RejectAsync(Changes(good, Change(opened.Stories["HU-2"], "2027-03-20", "2027-03-19")), "changes[1].startDate");
        await RejectAsync(Changes(), "changes");
        await RejectAsync(Changes(good, good), "changes");
        await RejectAsync(
            Changes([.. Enumerable.Range(0, 501).Select(_ => Change(Guid.CreateVersion7(), null, null))]), "changes");

        var schedule = await GetScheduleAsync(lina, opened);
        Assert.Equal(1, schedule.GetProperty("version").GetInt64());
        Assert.All(RowsOf(schedule), row =>
        {
            Assert.Null(row.Start);
            Assert.Null(row.Due);
        });
        Assert.Equal(0, await AuditedAsync(factory, opened, "HU-1"));
    }

    [Fact]
    public async Task DatesAbsentFromTheJsonClearTheSavedOnes()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var saved = await SendAsync(
            lina,
            HttpMethod.Put,
            ScheduleUrl(opened),
            Changes(Change(opened.Stories["HU-1"], "2027-03-01", "2027-03-05")),
            ifMatch: "\"1\"");
        await JsonOfAsync(saved);

        using var cleared = await SendAsync(
            lina, HttpMethod.Put, ScheduleUrl(opened), Changes(new { storyId = opened.Stories["HU-1"] }), ifMatch: "\"2\"");

        var schedule = await JsonOfAsync(cleared);
        Assert.Equal(3, schedule.GetProperty("version").GetInt64());
        Assert.Equal(("HU-1", null, null), RowsOf(schedule)[0]);
    }

    [Fact]
    public async Task AValueOfTheWrongTypeIs400()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var badDate = await SendAsync(
            lina,
            HttpMethod.Put,
            ScheduleUrl(opened),
            Changes(Change(opened.Stories["HU-1"], "mañana", null)),
            ifMatch: "\"1\"");
        using var badStory = await SendAsync(
            lina, HttpMethod.Put, ScheduleUrl(opened), Changes(new { storyId = "HU-1" }), ifMatch: "\"1\"");
        using var fraction = await SendAsync(
            lina, HttpMethod.Post, SuggestUrl(opened), new { startsOn = "2026-12-24", hoursPerDay = 4.5 });

        Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badStory.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, fraction.StatusCode);
        Assert.Equal(1, (await GetScheduleAsync(lina, opened)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task TheVersionAndThePauseAreChecked()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var body = Changes(Change(opened.Stories["HU-1"], "2027-03-01", "2027-03-05"));

        using var stale = await SendAsync(lina, HttpMethod.Put, ScheduleUrl(opened), body, ifMatch: "\"7\"");
        using var unversioned = await SendAsync(lina, HttpMethod.Put, ScheduleUrl(opened), body);
        using var pause = await SendAsync(lina, HttpMethod.Post, $"{opened.BoardUrl}/pause", ifMatch: "\"1\"");
        await JsonOfAsync(pause);
        using var paused = await SendAsync(lina, HttpMethod.Put, ScheduleUrl(opened), body, ifMatch: "\"2\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.PreconditionRequired, unversioned.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, paused.StatusCode);
        Assert.Equal("projects.project.paused", (await ProblemOfAsync(paused)).Code);
        Assert.Equal(0, await AuditedAsync(factory, opened, "HU-1"));
    }

    [Fact]
    public async Task TheSuggestionSkipsHolidaysRepeatsAndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var body = new { startsOn = "2026-12-24", hoursPerDay = 4 };

        using var first = await SendAsync(
            lina, HttpMethod.Post, SuggestUrl(opened), body, evidenceFile: "projects_schedule_suggestion.json");
        var suggestion = await JsonOfAsync(first);
        using var second = await SendAsync(lina, HttpMethod.Post, SuggestUrl(opened), body);

        Assert.Equal(["changes", "withoutEstimate", "conflicts"], NamesOf(suggestion));
        Assert.Empty(suggestion.GetProperty("conflicts").EnumerateArray());
        var changes = suggestion.GetProperty("changes").EnumerateArray().ToList();
        Assert.All(changes, change => Assert.Equal(["storyId", "startDate", "dueDate"], NamesOf(change)));
        Assert.Equal(
            [
                (opened.Stories["HU-1"], "2026-12-24", "2026-12-28"),
                (opened.Stories["HU-2"], "2026-12-29", "2026-12-30"),
                (opened.Stories["HU-3"], "2026-12-24", "2026-12-28"),
                (opened.Stories["HU-4"], "2026-12-24", "2026-12-28"),
            ],
            changes.Select(change => (
                change.GetProperty("storyId").GetGuid(),
                change.GetProperty("startDate").GetString()!,
                change.GetProperty("dueDate").GetString()!)));
        Assert.Empty(suggestion.GetProperty("withoutEstimate").EnumerateArray());
        Assert.Equal(suggestion.GetRawText(), (await JsonOfAsync(second)).GetRawText());
        Assert.Equal(1, (await GetScheduleAsync(lina, opened)).GetProperty("version").GetInt64());
        Assert.Equal(0, await AuditedAsync(factory, opened, "HU-1"));
    }

    [Fact]
    public async Task TheSuggestionRespectsTheSavedDependencies()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await SaveDependenciesAsync(lina, opened, "HU-1", 1, "HU-4");
        await SaveDependenciesAsync(lina, opened, "HU-3", 2, "HU-2");
        using var dated = await SendAsync(
            lina,
            HttpMethod.Put,
            ScheduleUrl(opened),
            Changes(Change(opened.Stories["HU-3"], "2026-12-24", "2026-12-24")),
            ifMatch: "\"3\"");
        await JsonOfAsync(dated);

        using var response = await SendAsync(
            lina, HttpMethod.Post, SuggestUrl(opened), new { startsOn = "2026-12-24", hoursPerDay = 8 });
        var suggestion = await JsonOfAsync(response);

        Assert.Equal(
            [
                (opened.Stories["HU-2"], "2026-12-24", "2026-12-24"),
                (opened.Stories["HU-4"], "2026-12-24", "2026-12-24"),
                (opened.Stories["HU-1"], "2026-12-28", "2026-12-28"),
            ],
            suggestion.GetProperty("changes").EnumerateArray().Select(change => (
                change.GetProperty("storyId").GetGuid(),
                change.GetProperty("startDate").GetString()!,
                change.GetProperty("dueDate").GetString()!)));
        var conflict = Assert.Single(suggestion.GetProperty("conflicts").EnumerateArray());
        Assert.Equal(["storyId", "dependsOnStoryId"], NamesOf(conflict));
        Assert.Equal(opened.Stories["HU-3"], conflict.GetProperty("storyId").GetGuid());
        Assert.Equal(opened.Stories["HU-2"], conflict.GetProperty("dependsOnStoryId").GetGuid());

        using var applied = await SendAsync(
            lina,
            HttpMethod.Put,
            ScheduleUrl(opened),
            new { changes = suggestion.GetProperty("changes") },
            ifMatch: "\"4\"");
        var saved = await JsonOfAsync(applied);
        var conflicting = saved.GetProperty("stories").EnumerateArray()
            .ToDictionary(story => story.GetProperty("key").GetString()!, story => story.GetProperty("dependencyConflict").GetBoolean());
        Assert.False(conflicting["HU-1"]);
        Assert.True(conflicting["HU-3"]);
    }

    private static async Task SaveDependenciesAsync(
        HttpClient client, OpenedBoard opened, string key, long version, string dependsOn)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Put,
            $"{opened.StoryUrl(key)}/dependencies",
            new { dependsOnStoryIds = new[] { opened.Stories[dependsOn] } },
            ifMatch: $"\"{version}\"");
        await JsonOfAsync(response);
    }

    [Fact]
    public async Task OnlyAManagerChangesOrSuggests()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var save = await SendAsync(
            walter,
            HttpMethod.Put,
            ScheduleUrl(opened),
            Changes(Change(opened.Stories["HU-1"], "2027-03-01", null)),
            ifMatch: "\"1\"");
        using var suggest = await SendAsync(walter, HttpMethod.Post, SuggestUrl(opened), new { startsOn = "2026-12-24" });

        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, suggest.StatusCode);
    }
}
