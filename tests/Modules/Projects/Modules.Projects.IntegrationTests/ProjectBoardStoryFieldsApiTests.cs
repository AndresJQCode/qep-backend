using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-25 (tarjeta 779): fecha objetivo, horas estimadas y criterios de cada historia en el tablero. Los esperados son los
/// literales del seed de <see cref="ProjectsQuotationSeed"/> (8 h por ítem, «Integraciones», HU-5).</summary>
public sealed class ProjectBoardStoryFieldsApiTests
{
    // El 19 a las 23:30 en Bogotá: en UTC ya es el 20.
    private static readonly DateTimeOffset LateOnThe19th = new(2026, 12, 20, 4, 30, 0, TimeSpan.Zero);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static JsonElement StoryOf(JsonElement board, string key) =>
        board.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("key").GetString() == key);

    [Fact]
    public async Task TheBoardShowsDueDateEstimateCriteriaAndOverdue()
    {
        var clock = new MutableTenantClock(LateOnThe19th);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        var created = StoryOf(await opened.GetBoardAsync(walter), "HU-1");
        Assert.Equal(480, created.GetProperty("estimatedMinutes").GetInt32());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("dueDate").ValueKind);
        Assert.Equal(0, created.GetProperty("criteriaTotal").GetInt32());
        Assert.False(created.GetProperty("overEstimate").GetBoolean());
        Assert.False(created.GetProperty("overdue").GetBoolean());

        using var edited = await SendAsync(
            walter,
            HttpMethod.Put,
            opened.StoryUrl("HU-1"),
            new
            {
                title = "Talleres con el cliente",
                epicId = opened.Epics["Descubrimiento"],
                dueDate = "2026-12-19",
                criteria = new object[] { new { text = "Agenda enviada al cliente", done = true }, new { text = "Acta firmada", done = false } },
            },
            ifMatch: "\"1\"");
        await JsonOfAsync(edited);
        using var logged = await LogTimeAsync(walter, opened, "HU-1", new { date = "2026-12-19", minutes = 481 });
        await JsonOfAsync(logged, HttpStatusCode.Created);

        using var read = await SendAsync(walter, HttpMethod.Get, opened.BoardUrl, evidenceFile: "projects_board_story_fields.json");
        var story = StoryOf(await JsonOfAsync(read), "HU-1");
        Assert.Equal("2026-12-19", story.GetProperty("dueDate").GetString());
        Assert.Equal(480, story.GetProperty("estimatedMinutes").GetInt32());
        Assert.Equal(1, story.GetProperty("criteriaDone").GetInt32());
        Assert.Equal(2, story.GetProperty("criteriaTotal").GetInt32());
        Assert.True(story.GetProperty("overEstimate").GetBoolean());
        Assert.False(story.GetProperty("overdue").GetBoolean());

        clock.UtcNow = new DateTimeOffset(2026, 12, 20, 5, 0, 0, TimeSpan.Zero);
        Assert.True(StoryOf(await opened.GetBoardAsync(walter), "HU-1").GetProperty("overdue").GetBoolean());

        using var moved = await SendAsync(
            walter, HttpMethod.Post, $"{opened.StoryUrl("HU-1")}/move", new { column = "Done" }, ifMatch: "\"2\"");
        await JsonOfAsync(moved);
        Assert.False(StoryOf(await opened.GetBoardAsync(walter), "HU-1").GetProperty("overdue").GetBoolean());
    }

    [Fact]
    public async Task EveryBoardResponseCarriesTheStoryFields()
    {
        var clock = new MutableTenantClock(LateOnThe19th);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina, HttpMethod.Post, $"{opened.BoardUrl}/optional-phases/{IntegrationsPhase}", ifMatch: "\"1\"");

        var added = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal(480, StoryOf(added, "HU-5").GetProperty("estimatedMinutes").GetInt32());
        Assert.Equal((await opened.GetBoardAsync(lina)).GetRawText(), added.GetRawText());
    }
}
