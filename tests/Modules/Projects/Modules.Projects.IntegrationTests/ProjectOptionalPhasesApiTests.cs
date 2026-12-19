using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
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

    private static string AddUrl(OpenedBoard opened, Guid phaseId) => $"{opened.BoardUrl}/optional-phases/{phaseId}";

    [Fact]
    public async Task AddingTheOptionalPhaseCreatesItsEpicAndStoriesInToDo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), evidenceFile: "projects_optional_phase_added.json", ifMatch: "\"1\"");

        var board = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/tenants/{TenantId}/projects/{opened.ProjectId}", response.Headers.Location?.OriginalString);
        var epics = board.GetProperty("epics").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], epics.Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal([1, 2, 3], epics.Select(epic => epic.GetProperty("position").GetInt32()));
        Assert.Equal(IntegrationsPhase, epics[2].GetProperty("sourcePhaseId").GetGuid());
        var stories = board.GetProperty("stories").EnumerateArray().ToList();
        Assert.Equal(["HU-1", "HU-2", "HU-3", "HU-4", "HU-5"], stories.Select(story => story.GetProperty("key").GetString()));
        var added = stories[4];
        Assert.Equal("Conector con el ERP", added.GetProperty("title").GetString());
        Assert.Equal(epics[2].GetProperty("id").GetGuid(), added.GetProperty("epicId").GetGuid());
        Assert.Equal("ToDo", added.GetProperty("column").GetString());
        Assert.False(added.GetProperty("outOfScope").GetBoolean());
        Assert.Equal(0, board.GetProperty("outOfScopeCount").GetInt32());
        Assert.Equal(5, board.GetProperty("storiesTotal").GetInt32());
        Assert.Equal(2, board.GetProperty("version").GetInt64());
        Assert.Equal(0, board.GetProperty("availableOptionalPhases").GetArrayLength());
        Assert.Equal(board.GetRawText(), (await opened.GetBoardAsync(lina)).GetRawText());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.optional_phase_added", opened.ProjectId.ToString()));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
                .FindAsync(Guid.Parse(TenantId), opened.ProjectId, TestContext.Current.CancellationToken);
            var story = Assert.Single(project!.Stories, candidate => candidate.Key == "HU-5");
            Assert.Equal(ConnectorItem, story.SourceItemId);
            Assert.Equal(MobileServiceType, story.ServiceTypeId);
        }

        using var detail = await SendAsync(lina, HttpMethod.Get, $"{opened.StoriesUrl}/{added.GetProperty("id").GetGuid()}");
        var detailBody = await JsonOfAsync(detail);
        var quoted = detailBody.GetProperty("quotedItem");
        Assert.Equal("Conector con el ERP", quoted.GetProperty("text").GetString());
        Assert.Equal("Integraciones", quoted.GetProperty("phaseName").GetString());
        var activity = Assert.Single(detailBody.GetProperty("activity").EnumerateArray());
        Assert.Equal("Created", activity.GetProperty("kind").GetString());
        Assert.Equal("Lina Líder", activity.GetProperty("actorName").GetString());
    }
}
