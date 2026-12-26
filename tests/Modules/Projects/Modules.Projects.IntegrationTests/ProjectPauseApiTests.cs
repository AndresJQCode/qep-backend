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
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], ActionsOf(board));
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
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], ActionsOf(managerBoard));
        Assert.Empty(ActionsOf(await JsonOfAsync(asReader)));
        Assert.Empty(ActionsOf(await JsonOfAsync(asWorker)));
        var phases = (await JsonOfAsync(scope)).GetProperty("phases");
        Assert.Equal(3, phases.GetArrayLength());
        Assert.Empty(ActionsOf(await JsonOfAsync(story)));
        var row = Assert.Single((await JsonOfAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(opened.ProjectId, row.GetProperty("id").GetGuid());
        Assert.Equal("Paused", row.GetProperty("status").GetString());
    }

    private static List<string?> PausedActionsOf(JsonElement body) =>
        [.. body.GetProperty("pausedActions").EnumerateArray().Select(action => action.GetString())];

    [Fact]
    public async Task APausedBoardListsWhatEachCallerCouldDoOnceResumed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var reader = CreateReader(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var active = await SendAsync(lina, HttpMethod.Get, opened.BoardUrl, evidenceFile: "projects_board_active_paused_actions.json");
        var activeBoard = await JsonOfAsync(active);
        Assert.Equal(JsonValueKind.Array, activeBoard.GetProperty("pausedActions").ValueKind);
        Assert.Empty(PausedActionsOf(activeBoard));

        await PauseAsync(lina, opened, 1);
        using var asManager = await SendAsync(lina, HttpMethod.Get, opened.BoardUrl, evidenceFile: "projects_board_paused_actions.json");
        using var asWorker = await SendAsync(walter, HttpMethod.Get, opened.BoardUrl);
        using var asReader = await SendAsync(reader, HttpMethod.Get, opened.BoardUrl);

        var managerBoard = await JsonOfAsync(asManager);
        Assert.Equal(["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"], PausedActionsOf(managerBoard));
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], ActionsOf(managerBoard));
        var workerBoard = await JsonOfAsync(asWorker);
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], PausedActionsOf(workerBoard));
        Assert.Empty(ActionsOf(workerBoard));
        var readerBoard = await JsonOfAsync(asReader);
        Assert.Equal(JsonValueKind.Array, readerBoard.GetProperty("pausedActions").ValueKind);
        Assert.Empty(PausedActionsOf(readerBoard));
        Assert.Empty(ActionsOf(readerBoard));
    }

    [Fact]
    public async Task APausedStoryListsWhatEachCallerCouldDoOnceResumed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var created = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = "Soporte posterior", serviceTypeId = opened.DevelopmentType },
            ifMatch: "\"1\"");
        var added = await JsonOfAsync(created, HttpStatusCode.Created);
        var addedId = added.GetProperty("id").GetGuid();
        var addedUrl = $"{opened.StoriesUrl}/{addedId}";

        using var active = await SendAsync(
            lina, HttpMethod.Get, addedUrl, evidenceFile: "projects_story_detail_active_paused_actions.json");
        var activeDetail = await JsonOfAsync(active);
        Assert.Equal(JsonValueKind.Array, activeDetail.GetProperty("pausedActions").ValueKind);
        Assert.Empty(PausedActionsOf(activeDetail));

        var paused = await PauseAsync(lina, opened, 2);
        using var asManager = await SendAsync(lina, HttpMethod.Get, addedUrl, evidenceFile: "projects_story_detail_paused_actions.json");
        using var asWorker = await SendAsync(walter, HttpMethod.Get, addedUrl);
        using var scopeStory = await SendAsync(lina, HttpMethod.Get, opened.StoryUrl("HU-1"));
        // Un proyecto pausado no deja registrar tiempo: se reanuda, se registra por la ruta real y se vuelve a pausar.
        using var resumed = await SendAsync(
            lina, HttpMethod.Post, ResumeUrl(opened), ifMatch: $"\"{paused.GetProperty("version").GetInt64()}\"");
        await JsonOfAsync(resumed);
        using var logged = await SendAsync(walter, HttpMethod.Post, $"{addedUrl}/time-entries", new { date = "2026-01-02", minutes = 30 });
        Assert.True(logged.IsSuccessStatusCode);
        await PauseAsync(lina, opened, (await opened.GetBoardAsync(lina)).GetProperty("version").GetInt64());
        using var withTime = await SendAsync(lina, HttpMethod.Get, addedUrl);

        var managerDetail = await JsonOfAsync(asManager);
        Assert.Equal(["DeleteStory"], PausedActionsOf(managerDetail));
        Assert.Empty(ActionsOf(managerDetail));
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], PausedActionsOf(await JsonOfAsync(asWorker)));
        Assert.Empty(PausedActionsOf(await JsonOfAsync(scopeStory)));
        Assert.Empty(PausedActionsOf(await JsonOfAsync(withTime)));
    }

    [Fact]
    public async Task PauseResumeAndEveryWriteCarryPausedActions()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        var paused = await PauseAsync(lina, opened, 1, "projects_pause_paused_actions.json");
        Assert.Equal(["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"], PausedActionsOf(paused));
        using var resumed = await SendAsync(lina, HttpMethod.Post, ResumeUrl(opened), ifMatch: "\"2\"");
        var resumedBoard = await JsonOfAsync(resumed);
        Assert.Equal(JsonValueKind.Array, resumedBoard.GetProperty("pausedActions").ValueKind);
        Assert.Empty(PausedActionsOf(resumedBoard));
        using var epic = await SendAsync(lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte posterior" }, ifMatch: "\"3\"");
        var epicBoard = await JsonOfAsync(epic, HttpStatusCode.Created);
        Assert.Equal(JsonValueKind.Array, epicBoard.GetProperty("pausedActions").ValueKind);
        Assert.Empty(PausedActionsOf(epicBoard));
        using var move = await SendAsync(
            walter, HttpMethod.Post, $"{opened.StoryUrl("HU-1")}/move", new { column = "InProgress" }, ifMatch: "\"4\"");
        var movedDetail = await JsonOfAsync(move);
        Assert.Equal(JsonValueKind.Array, movedDetail.GetProperty("pausedActions").ValueKind);
        Assert.Empty(PausedActionsOf(movedDetail));
    }

    private static async Task AssertPausedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("projects.project.paused", (await ProblemOfAsync(response)).Code);
    }

    private static string KeysOf(JsonElement board, string collection, string property) =>
        string.Join('|', board.GetProperty(collection).EnumerateArray().Select(item => item.GetProperty(property).GetString()));

    [Fact]
    public async Task EveryStoryWriteOnAPausedProjectIs422Paused()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var addedResponse = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = "Integración con la pasarela de pagos", serviceTypeId = opened.DevelopmentType },
            ifMatch: "\"1\"");
        var added = await JsonOfAsync(addedResponse, HttpStatusCode.Created);
        var addedUrl = $"{opened.StoriesUrl}/{added.GetProperty("id").GetGuid()}";
        await PauseAsync(lina, opened, 2);

        using var move = await SendAsync(
            walter, HttpMethod.Post, $"{opened.StoryUrl("HU-1")}/move", new { column = "InProgress" },
            "projects_paused_move_story.json", "\"3\"");
        using var edit = await SendAsync(
            walter,
            HttpMethod.Put,
            opened.StoryUrl("HU-1"),
            new { title = "Talleres con el cliente, segunda ronda", description = (string?)null, assigneeMemberId = (Guid?)null, epicId = opened.Epics["Descubrimiento"], dueDate = (string?)null, criteria = Array.Empty<object>() },
            ifMatch: "\"3\"");
        using var create = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = "Soporte posterior", serviceTypeId = opened.DevelopmentType },
            "projects_paused_create_story.json", "\"3\"");
        using var delete = await SendAsync(lina, HttpMethod.Delete, addedUrl, ifMatch: "\"3\"");

        foreach (var response in new[] { move, edit, create, delete })
        {
            await AssertPausedAsync(response);
        }

        var board = await opened.GetBoardAsync(lina);
        Assert.Equal(3, board.GetProperty("version").GetInt64());
        Assert.Equal("HU-1|HU-2|HU-3|HU-4|HU-5", KeysOf(board, "stories", "key"));
        Assert.Equal("ToDo", board.GetProperty("stories")[0].GetProperty("column").GetString());
        Assert.Equal("Talleres con el cliente", board.GetProperty("stories")[0].GetProperty("title").GetString());
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.story.moved", opened.Stories["HU-1"].ToString()));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.story.updated", opened.Stories["HU-1"].ToString()));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.story.deleted", added.GetProperty("id").GetGuid().ToString()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.created", added.GetProperty("id").GetGuid().ToString()));
    }

    [Fact]
    public async Task EveryEpicAndPhaseWriteOnAPausedProjectIs422Paused()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await PauseAsync(lina, opened, 1);

        using var create = await SendAsync(
            lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte" }, "projects_paused_create_epic.json", "\"2\"");
        using var rename = await SendAsync(
            lina, HttpMethod.Put, $"{opened.EpicsUrl}/{opened.Epics["Descubrimiento"]}", new { name = "Descubrimiento y talleres" }, ifMatch: "\"2\"");
        using var phase = await SendAsync(
            lina, HttpMethod.Post, $"{opened.BoardUrl}/optional-phases/{IntegrationsPhase}",
            evidenceFile: "projects_paused_add_optional_phase.json", ifMatch: "\"2\"");
        var deliveryUrl = $"{opened.EpicsUrl}/{opened.Epics["Descubrimiento"]}/delivery";
        using var deliver = await SendAsync(
            lina, HttpMethod.Post, deliveryUrl, new { acceptedOn = "2026-01-15", acceptedByName = "Marta Ruiz" }, ifMatch: "\"2\"");
        using var revert = await SendAsync(lina, HttpMethod.Delete, deliveryUrl, ifMatch: "\"2\"");

        foreach (var response in new[] { create, rename, phase, deliver, revert })
        {
            await AssertPausedAsync(response);
        }

        var board = await opened.GetBoardAsync(lina);
        Assert.Equal("Descubrimiento|App móvil", KeysOf(board, "epics", "name"));
        Assert.Equal(IntegrationsPhase, Assert.Single(board.GetProperty("availableOptionalPhases").EnumerateArray()).GetProperty("phaseId").GetGuid());
        Assert.Equal(2, board.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task ResumingReopensEveryBoardWrite()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await PauseAsync(lina, opened, 1);

        using var resumed = await SendAsync(lina, HttpMethod.Post, ResumeUrl(opened), evidenceFile: "projects_resume.json", ifMatch: "\"2\"");

        var board = await JsonOfAsync(resumed);
        Assert.Equal("Active", board.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, board.GetProperty("pausedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, board.GetProperty("pausedByName").ValueKind);
        Assert.Equal(3, board.GetProperty("version").GetInt64());
        Assert.Equal(["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"], ActionsOf(board));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.resumed", opened.ProjectId.ToString()));

        // Las siete escrituras, encadenando la versión que devuelve cada una.
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var move = await SendAsync(
            walter, HttpMethod.Post, $"{opened.StoryUrl("HU-1")}/move", new { column = "InProgress" }, ifMatch: "\"3\"");
        var moved = await JsonOfAsync(move);
        using var edit = await SendAsync(
            walter,
            HttpMethod.Put,
            opened.StoryUrl("HU-1"),
            new { title = "Talleres con el cliente, segunda ronda", description = (string?)null, assigneeMemberId = (Guid?)null, epicId = opened.Epics["Descubrimiento"], dueDate = (string?)null, criteria = Array.Empty<object>() },
            ifMatch: $"\"{moved.GetProperty("version").GetInt64()}\"");
        var edited = await JsonOfAsync(edit);
        using var create = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = "Soporte posterior", serviceTypeId = opened.DevelopmentType },
            ifMatch: $"\"{edited.GetProperty("version").GetInt64()}\"");
        var created = await JsonOfAsync(create, HttpStatusCode.Created);
        using var delete = await SendAsync(
            lina, HttpMethod.Delete, $"{opened.StoriesUrl}/{created.GetProperty("id").GetGuid()}",
            ifMatch: $"\"{created.GetProperty("version").GetInt64()}\"");
        var deleted = await JsonOfAsync(delete);
        using var epic = await SendAsync(
            lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte" }, ifMatch: $"\"{deleted.GetProperty("version").GetInt64()}\"");
        var withEpic = await JsonOfAsync(epic, HttpStatusCode.Created);
        var supportEpic = withEpic.GetProperty("epics").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Soporte");
        using var rename = await SendAsync(
            lina, HttpMethod.Put, $"{opened.EpicsUrl}/{supportEpic.GetProperty("id").GetGuid()}", new { name = "Soporte y mejoras" },
            ifMatch: $"\"{withEpic.GetProperty("version").GetInt64()}\"");
        var renamed = await JsonOfAsync(rename);
        using var phase = await SendAsync(
            lina, HttpMethod.Post, $"{opened.BoardUrl}/optional-phases/{IntegrationsPhase}",
            ifMatch: $"\"{renamed.GetProperty("version").GetInt64()}\"");
        var final = await JsonOfAsync(phase, HttpStatusCode.Created);

        Assert.Equal("Descubrimiento|App móvil|Soporte y mejoras|Integraciones", KeysOf(final, "epics", "name"));
        Assert.Equal(10, final.GetProperty("version").GetInt64());
    }

    private static async Task<List<Guid>> ListIdsAsync(HttpClient client, string query, string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}{query}", evidenceFile: evidenceFile);
        return [.. (await JsonOfAsync(response)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];
    }

    [Fact]
    public async Task TheListFilteredByPausedReturnsOnlyThePausedProjects()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var manager = CreateManager(factory);
        using var blank = await CreateBlankProjectAsync(
            manager,
            new { name = "Mantenimiento del portal", customerId = opened.Setup.CustomerId, responsibleMemberId = opened.Setup.Members.Worker.MembershipId });
        var blankId = (await JsonOfAsync(blank, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await PauseAsync(lina, opened, 1);

        var paused = await ListIdsAsync(manager, "?status=Paused", "projects_list_paused.json");
        var active = await ListIdsAsync(manager, "?status=Active");
        var all = await ListIdsAsync(manager, string.Empty);
        var lowerCase = await ListIdsAsync(manager, "?status=paused");

        Assert.Equal([opened.ProjectId], paused);
        Assert.Equal([blankId], active);
        Assert.Equal(2, all.Count);
        Assert.Contains(opened.ProjectId, all);
        Assert.Contains(blankId, all);
        Assert.Equal(paused, lowerCase);

        using var resumed = await SendAsync(lina, HttpMethod.Post, ResumeUrl(opened), ifMatch: "\"2\"");
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Empty(await ListIdsAsync(manager, "?status=Paused"));
    }

    [Fact]
    public async Task PausingTwiceIs422AlreadyPausedAndResumingAnActiveProjectIs422NotPaused()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var notPaused = await SendAsync(
            lina, HttpMethod.Post, ResumeUrl(opened), evidenceFile: "projects_resume_not_paused.json", ifMatch: "\"1\"");
        await PauseAsync(lina, opened, 1);
        using var again = await SendAsync(
            lina, HttpMethod.Post, PauseUrl(opened), evidenceFile: "projects_pause_already_paused.json", ifMatch: "\"2\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, notPaused.StatusCode);
        Assert.Equal("projects.project.not_paused", (await ProblemOfAsync(notPaused)).Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        Assert.Equal("projects.project.already_paused", (await ProblemOfAsync(again)).Code);
        Assert.Equal(2, (await opened.GetBoardAsync(lina)).GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.paused", opened.ProjectId.ToString()));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.project.resumed", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task WithoutProjectsManagePauseAndResumeAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var manager = CreateManager(factory);

        using var pause = await SendAsync(
            walter, HttpMethod.Post, PauseUrl(opened), evidenceFile: "projects_pause_forbidden.json", ifMatch: "\"1\"");
        using var resume = await SendAsync(walter, HttpMethod.Post, ResumeUrl(opened), ifMatch: "\"1\"");
        using var otherTenant = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl(OtherTenantId)}/{opened.ProjectId}/pause", ifMatch: "\"1\"");

        // La política de la ruta corta antes del handler: 403 (nunca 404) y sin cuerpo.
        Assert.Equal(HttpStatusCode.Forbidden, pause.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, resume.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal("Active", (await opened.GetBoardAsync(manager)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AStaleIfMatchIs412AMissingOneIs428AndAnUnknownProjectIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var stale = await SendAsync(
            lina, HttpMethod.Post, PauseUrl(opened), evidenceFile: "projects_pause_stale_version.json", ifMatch: "\"2\"");
        using var withoutHeader = await SendAsync(lina, HttpMethod.Post, PauseUrl(opened));
        using var unknown = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/pause", ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal((HttpStatusCode)428, withoutHeader.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(withoutHeader)).Code);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(unknown)).Code);
        Assert.Equal("Active", (await opened.GetBoardAsync(lina)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task TwoPausesAtOnceLeaveOnePause()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        var responses = await Task.WhenAll(
            SendAsync(lina, HttpMethod.Post, PauseUrl(opened), ifMatch: "\"1\""),
            SendAsync(lina, HttpMethod.Post, PauseUrl(opened), ifMatch: "\"1\""));
        using var one = responses[0];
        using var two = responses[1];

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], responses);
        var board = await opened.GetBoardAsync(lina);
        Assert.Equal("Paused", board.GetProperty("status").GetString());
        Assert.Equal(2, board.GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.paused", opened.ProjectId.ToString()));
    }
}
