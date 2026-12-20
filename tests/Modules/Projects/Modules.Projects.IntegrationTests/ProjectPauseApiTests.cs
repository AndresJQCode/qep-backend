using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-20 (pausar y reanudar un proyecto), pasos 7 a 9. Los esperados son los literales del seed de
/// <see cref="ProjectsQuotationSeed"/> («Lina Líder», HU-1, «Integraciones», las listas de acciones escritas) y del contrato
/// (<c>projects.project.paused</c>), no lo que calcula el código.</summary>
public sealed class ProjectPauseApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static List<string?> ActionsOf(JsonElement body) =>
        [.. body.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString())];

    private static string PauseUrl(OpenedBoard opened) => $"{opened.BoardUrl}/pause";

    private static string ResumeUrl(OpenedBoard opened) => $"{opened.BoardUrl}/resume";

    /// <summary>Pausa por la ruta real con el cliente de Lina y devuelve el tablero pausado.</summary>
    private static async Task<JsonElement> PauseAsync(
        HttpClient lina, OpenedBoard opened, long version, string? evidenceFile = null)
    {
        using var response = await SendAsync(lina, HttpMethod.Post, PauseUrl(opened), evidenceFile: evidenceFile, ifMatch: $"\"{version}\"");
        return await JsonOfAsync(response);
    }

    [Fact]
    public async Task PausingReturnsThePausedBoardWithWhoAndWhen()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var before = DateTimeOffset.UtcNow;

        using var response = await SendAsync(lina, HttpMethod.Post, PauseUrl(opened), evidenceFile: "projects_pause.json", ifMatch: "\"1\"");
        var after = DateTimeOffset.UtcNow;

        var board = await JsonOfAsync(response);
        Assert.Equal("Paused", board.GetProperty("status").GetString());
        Assert.Equal(2, board.GetProperty("version").GetInt64());
        var pausedAt = board.GetProperty("pausedAt").GetDateTimeOffset();
        Assert.InRange(pausedAt, before.AddSeconds(-1), after.AddSeconds(1));
        Assert.Equal("Lina Líder", board.GetProperty("pausedByName").GetString());
        Assert.Equal(["Resume"], ActionsOf(board));
        Assert.Equal(board.GetRawText(), (await opened.GetBoardAsync(lina)).GetRawText());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.paused", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task APausedProjectStillReadsAndOffersOnlyResume()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        await PauseAsync(lina, opened, 1);

        using var asManager = await SendAsync(manager, HttpMethod.Get, opened.BoardUrl, evidenceFile: "projects_board_paused.json");
        using var asReader = await SendAsync(reader, HttpMethod.Get, opened.BoardUrl);
        using var asWorker = await SendAsync(walter, HttpMethod.Get, opened.BoardUrl);
        using var scope = await SendAsync(reader, HttpMethod.Get, $"{opened.BoardUrl}/quoted-scope");
        using var story = await SendAsync(walter, HttpMethod.Get, opened.StoryUrl("HU-1"));
        using var list = await SendAsync(manager, HttpMethod.Get, ProjectsUrl());

        var managerBoard = await JsonOfAsync(asManager);
        Assert.Equal("Paused", managerBoard.GetProperty("status").GetString());
        Assert.Equal(["Resume"], ActionsOf(managerBoard));
        Assert.Empty(ActionsOf(await JsonOfAsync(asReader)));
        Assert.Empty(ActionsOf(await JsonOfAsync(asWorker)));
        var phases = (await JsonOfAsync(scope)).GetProperty("phases");
        Assert.Equal(3, phases.GetArrayLength());
        Assert.Empty(ActionsOf(await JsonOfAsync(story)));
        var row = Assert.Single((await JsonOfAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(opened.ProjectId, row.GetProperty("id").GetGuid());
        Assert.Equal("Paused", row.GetProperty("status").GetString());
    }
}
