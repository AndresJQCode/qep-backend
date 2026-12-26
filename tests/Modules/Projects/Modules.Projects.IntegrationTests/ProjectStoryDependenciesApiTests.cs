using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-25 (tarjeta 786), paso 8: <c>PUT …/stories/{storyId}/dependencies</c>, <c>POST …/schedule/preview</c> y los campos nuevos
/// del <c>GET …/schedule</c> por HTTP. Los esperados son literales del seed de <see cref="ProjectsQuotationSeed"/> (cuatro historias, país
/// <c>CO</c>) y del contrato.</summary>
public sealed class ProjectStoryDependenciesApiTests
{
    private const string Cycle = "projects.schedule.dependency_cycle";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static string[] NamesOf(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];

    private static string ScheduleUrl(OpenedBoard opened) => $"{opened.BoardUrl}/schedule";

    private static string PreviewUrl(OpenedBoard opened) => $"{ScheduleUrl(opened)}/preview";

    private static string DependenciesUrl(OpenedBoard opened, string key) => $"{opened.StoryUrl(key)}/dependencies";

    private static object DependsOn(params Guid[] dependsOnStoryIds) => new { dependsOnStoryIds };

    private static object Change(Guid storyId, string startDate, string dueDate) => new { storyId, startDate, dueDate };

    private static object Changes(params object[] changes) => new { changes };

    private static async Task<JsonElement> GetScheduleAsync(HttpClient client, OpenedBoard opened)
    {
        using var response = await SendAsync(client, HttpMethod.Get, ScheduleUrl(opened));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> SaveDependenciesAsync(
        HttpClient client, OpenedBoard opened, string key, long version, params Guid[] dependsOn)
    {
        using var response = await SendAsync(
            client, HttpMethod.Put, DependenciesUrl(opened, key), DependsOn(dependsOn), ifMatch: $"\"{version}\"");
        return await JsonOfAsync(response);
    }

    private static JsonElement StoryOf(JsonElement schedule, string key) =>
        schedule.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("key").GetString() == key);

    private static Guid[] DependenciesOf(JsonElement schedule, string key) =>
        [.. StoryOf(schedule, key).GetProperty("dependsOnStoryIds").EnumerateArray().Select(id => id.GetGuid())];

    [Fact]
    public async Task DependenciesAreSavedShownAndAudited()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina,
            HttpMethod.Put,
            DependenciesUrl(opened, "HU-2"),
            DependsOn(opened.Stories["HU-1"]),
            evidenceFile: "projects_story_dependencies_saved.json",
            ifMatch: "\"1\"");

        var saved = await JsonOfAsync(response);
        Assert.Equal(2, saved.GetProperty("version").GetInt64());
        Assert.Equal([opened.Stories["HU-1"]], DependenciesOf(saved, "HU-2"));
        Assert.False(StoryOf(saved, "HU-2").GetProperty("dependencyConflict").GetBoolean());
        Assert.Equal(saved.GetRawText(), (await GetScheduleAsync(lina, opened)).GetRawText());
        Assert.Equal(
            1, await CountAuditEntriesAsync(factory, "projects.story.updated", opened.Stories["HU-2"].ToString()));
    }

    [Fact]
    public async Task AnOldTabDoesNotClearThem()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        // Editar una historia pide projects.work; las fechas y las dependencias, projects.manage.
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        await SaveDependenciesAsync(lina, opened, "HU-2", 1, opened.Stories["HU-1"]);

        using var dates = await SendAsync(
            lina,
            HttpMethod.Put,
            ScheduleUrl(opened),
            Changes(Change(opened.Stories["HU-2"], "2027-03-08", "2027-03-09")),
            ifMatch: "\"2\"");
        await JsonOfAsync(dates);
        var story = (await opened.GetBoardAsync(lina)).GetProperty("stories").EnumerateArray()
            .Single(candidate => candidate.GetProperty("key").GetString() == "HU-2");
        using var edited = await SendAsync(
            worker,
            HttpMethod.Put,
            opened.StoryUrl("HU-2"),
            new
            {
                title = "Título nuevo",
                epicId = story.GetProperty("epicId").GetString(),
                criteria = Array.Empty<object>(),
            },
            ifMatch: "\"3\"");
        await JsonOfAsync(edited);

        Assert.Equal([opened.Stories["HU-1"]], DependenciesOf(await GetScheduleAsync(lina, opened), "HU-2"));
    }

    [Fact]
    public async Task AnIndirectCycleIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await SaveDependenciesAsync(lina, opened, "HU-1", 1, opened.Stories["HU-2"]);
        await SaveDependenciesAsync(lina, opened, "HU-2", 2, opened.Stories["HU-3"]);

        async Task RejectAsync(object body, string expectedCode, string field)
        {
            using var response = await SendAsync(
                lina, HttpMethod.Put, DependenciesUrl(opened, "HU-3"), body, ifMatch: "\"3\"");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal(expectedCode, code);
            Assert.Equal([field], errors.Keys);
        }

        await RejectAsync(DependsOn(opened.Stories["HU-1"]), Cycle, "dependsOnStoryIds[0]");
        await RejectAsync(DependsOn(Guid.CreateVersion7()), "validation.failed", "dependsOnStoryIds[0]");
        await RejectAsync(new { }, "validation.failed", "dependsOnStoryIds");

        var schedule = await GetScheduleAsync(lina, opened);
        Assert.Equal(3, schedule.GetProperty("version").GetInt64());
        Assert.Empty(DependenciesOf(schedule, "HU-3"));
    }

    [Fact]
    public async Task DeletingAStoryClearsItsDependencies()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var created = await SendAsync(
            lina,
            HttpMethod.Post,
            opened.StoriesUrl,
            new { title = "Integración con la pasarela de pagos", serviceTypeId = opened.DevelopmentType },
            ifMatch: "\"1\"");
        var added = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await SaveDependenciesAsync(lina, opened, "HU-1", 2, added);

        using var deleted = await SendAsync(lina, HttpMethod.Delete, $"{opened.StoriesUrl}/{added}", ifMatch: "\"3\"");

        Assert.True(deleted.IsSuccessStatusCode, await BodyAsync(deleted));
        Assert.Empty(DependenciesOf(await GetScheduleAsync(lina, opened), "HU-1"));
    }

    [Fact]
    public async Task ThePreviewSkipsTheHolidayAndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var dated = await SendAsync(
            lina,
            HttpMethod.Put,
            ScheduleUrl(opened),
            Changes(
                Change(opened.Stories["HU-1"], "2026-12-21", "2026-12-22"),
                Change(opened.Stories["HU-2"], "2026-12-23", "2026-12-24")),
            ifMatch: "\"1\"");
        await JsonOfAsync(dated);
        await SaveDependenciesAsync(lina, opened, "HU-2", 2, opened.Stories["HU-1"]);
        var before = await GetScheduleAsync(lina, opened);
        var body = Changes(Change(opened.Stories["HU-1"], "2026-12-21", "2026-12-24"));

        using var response = await SendAsync(
            lina, HttpMethod.Post, PreviewUrl(opened), body, evidenceFile: "projects_schedule_preview.json");
        var preview = await JsonOfAsync(response);

        Assert.Equal(["changes", "conflicts", "endsOn", "previousEndsOn"], NamesOf(preview));
        var changes = preview.GetProperty("changes").EnumerateArray().ToList();
        Assert.All(changes, change => Assert.Equal(["storyId", "startDate", "dueDate", "moved"], NamesOf(change)));
        Assert.Equal(
            [
                (opened.Stories["HU-1"], "2026-12-21", "2026-12-24", false),
                (opened.Stories["HU-2"], "2026-12-28", "2026-12-29", true),
            ],
            changes.Select(change => (
                change.GetProperty("storyId").GetGuid(),
                change.GetProperty("startDate").GetString()!,
                change.GetProperty("dueDate").GetString()!,
                change.GetProperty("moved").GetBoolean())));
        Assert.Empty(preview.GetProperty("conflicts").EnumerateArray());
        Assert.Equal(before.GetProperty("endsOn").GetString(), preview.GetProperty("previousEndsOn").GetString());
        Assert.Equal(before.GetRawText(), (await GetScheduleAsync(lina, opened)).GetRawText());

        using var kept = await SendAsync(
            lina,
            HttpMethod.Post,
            PreviewUrl(opened),
            Changes(
                Change(opened.Stories["HU-1"], "2026-12-21", "2026-12-24"),
                Change(opened.Stories["HU-2"], "2026-12-23", "2026-12-24")));
        var conflict = Assert.Single((await JsonOfAsync(kept)).GetProperty("conflicts").EnumerateArray());
        Assert.Equal(["storyId", "dependsOnStoryId"], NamesOf(conflict));
        Assert.Equal(opened.Stories["HU-2"], conflict.GetProperty("storyId").GetGuid());
        Assert.Equal(opened.Stories["HU-1"], conflict.GetProperty("dependsOnStoryId").GetGuid());
    }

    [Fact]
    public async Task TheVersionAndThePauseAreChecked()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var url = DependenciesUrl(opened, "HU-2");
        var body = DependsOn(opened.Stories["HU-1"]);

        using var stale = await SendAsync(lina, HttpMethod.Put, url, body, ifMatch: "\"7\"");
        using var unversioned = await SendAsync(lina, HttpMethod.Put, url, body);
        using var pause = await SendAsync(lina, HttpMethod.Post, $"{opened.BoardUrl}/pause", ifMatch: "\"1\"");
        await JsonOfAsync(pause);
        using var paused = await SendAsync(lina, HttpMethod.Put, url, body, ifMatch: "\"2\"");
        using var preview = await SendAsync(
            lina,
            HttpMethod.Post,
            PreviewUrl(opened),
            Changes(Change(opened.Stories["HU-1"], "2027-03-01", "2027-03-05")));

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.PreconditionRequired, unversioned.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, paused.StatusCode);
        Assert.Equal("projects.project.paused", (await ProblemOfAsync(paused)).Code);
        await JsonOfAsync(preview);
        Assert.Equal(
            0, await CountAuditEntriesAsync(factory, "projects.story.updated", opened.Stories["HU-2"].ToString()));
    }
}
