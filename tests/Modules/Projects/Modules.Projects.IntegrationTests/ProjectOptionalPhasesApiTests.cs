using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19 (agregar una fase opcional), pasos 4 a 7. Los esperados son los literales del seed de
/// <see cref="ProjectsQuotationSeed"/> («Integraciones», HU-5, «Conector con el ERP», las listas de acciones escritas), no lo que calcula el
/// código.</summary>
public sealed class ProjectOptionalPhasesApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static List<string?> ActionsOf(JsonElement board) =>
        [.. board.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString())];

    [Fact]
    public async Task TheBoardListsTheOptionalPhasesNotYetInTheProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var reader = CreateReader(factory);
        using var manager = CreateManager(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var asReader = await SendAsync(reader, HttpMethod.Get, opened.BoardUrl, evidenceFile: "projects_board_available_optional_phases.json");
        using var asManager = await SendAsync(manager, HttpMethod.Get, opened.BoardUrl);
        using var asWorker = await SendAsync(walter, HttpMethod.Get, opened.BoardUrl);

        var board = await JsonOfAsync(asReader);
        var available = Assert.Single(board.GetProperty("availableOptionalPhases").EnumerateArray());
        Assert.Equal(IntegrationsPhase, available.GetProperty("phaseId").GetGuid());
        Assert.Equal("Integraciones", available.GetProperty("name").GetString());
        Assert.Equal(1, available.GetProperty("itemsCount").GetInt32());
        Assert.Empty(ActionsOf(board));
        Assert.Equal(
            ["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"], ActionsOf(await JsonOfAsync(asManager)));
        Assert.Equal(["MoveStory", "EditStory"], ActionsOf(await JsonOfAsync(asWorker)));
    }

    [Fact]
    public async Task ABlankProjectHasNoAvailableOptionalPhases()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        var blankId = await InsertBlankProjectAsync(factory, opened.Setup.Members.Worker.MembershipId);
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Get, $"{ProjectsUrl()}/{blankId}", evidenceFile: "projects_board_blank_no_optional_phases.json");

        var board = await JsonOfAsync(response);
        var available = board.GetProperty("availableOptionalPhases");
        Assert.Equal(JsonValueKind.Array, available.ValueKind);
        Assert.Equal(0, available.GetArrayLength());
        Assert.Equal(ActionsOf(await opened.GetBoardAsync(manager)), ActionsOf(board));
    }
}
