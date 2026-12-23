using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19 (detalle, edición y movimiento de historias), pasos 4 a 6. Los esperados son los literales del seed de
/// <see cref="ProjectsQuotationSeed"/>; el proyecto lo crea la API de la rebanada 1.</summary>
public sealed class ProjectStoryApiTests
{
    private sealed record Opened(Setup Setup, Guid ProjectId, Dictionary<string, Guid> Stories, Dictionary<string, Guid> Epics) : IDisposable
    {
        public void Dispose() => Setup.Dispose();
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>El proyecto del seed creado por <c>POST /from-quotation</c>, con las claves HU-n y los nombres de épica resueltos a ids.</summary>
    private static async Task<Opened> OpenProjectAsync(QepApiFactory factory)
    {
        var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        return new Opened(
            setup,
            board.GetProperty("id").GetGuid(),
            board.GetProperty("stories").EnumerateArray().ToDictionary(story => story.GetProperty("key").GetString()!, story => story.GetProperty("id").GetGuid()),
            board.GetProperty("epics").EnumerateArray().ToDictionary(epic => epic.GetProperty("name").GetString()!, epic => epic.GetProperty("id").GetGuid()));
    }

    private static string StoryUrl(Opened opened, string key, string? tenantId = null) =>
        $"{ProjectsUrl(tenantId ?? TenantId)}/{opened.ProjectId}/stories/{opened.Stories[key]}";

    [Fact]
    public async Task TheDetailReadsTheStoryWithItsQuotedItemAndActivity()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, StoryUrl(opened, "HU-1"), evidenceFile: "projects_story_detail.json");

        var story = await JsonOfAsync(response);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        // La SPA no lee el ETag por CORS: la versión viaja también en el cuerpo y coincide con la cabecera.
        Assert.Equal(1, story.GetProperty("version").GetInt64());
        Assert.Equal(opened.Stories["HU-1"], story.GetProperty("id").GetGuid());
        Assert.Equal("HU-1", story.GetProperty("key").GetString());
        Assert.Equal("Talleres con el cliente", story.GetProperty("title").GetString());
        Assert.Equal("ToDo", story.GetProperty("column").GetString());
        Assert.Equal(opened.Epics["Descubrimiento"], story.GetProperty("epicId").GetGuid());
        foreach (var property in new[] { "description", "dueDate", "assigneeMemberId", "assigneeName" })
        {
            Assert.Equal(JsonValueKind.Null, story.GetProperty(property).ValueKind);
        }

        Assert.False(story.GetProperty("outOfScope").GetBoolean());
        var quoted = story.GetProperty("quotedItem");
        Assert.Equal("Talleres con el cliente", quoted.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, quoted.GetProperty("detail").ValueKind);
        Assert.Equal("Descubrimiento", quoted.GetProperty("phaseName").GetString());
        // El seed no crea el tipo de servicio del ítem: el id no resuelve a un nombre y viaja null.
        Assert.Equal(JsonValueKind.Null, quoted.GetProperty("serviceTypeName").ValueKind);
        Assert.Empty(story.GetProperty("criteria").EnumerateArray());
        var activity = Assert.Single(story.GetProperty("activity").EnumerateArray());
        Assert.Equal("Created", activity.GetProperty("kind").GetString());
        Assert.NotEqual(default, activity.GetProperty("at").GetDateTimeOffset());
        // Quien creó el proyecto (el cliente manager de la prueba) no tiene membresía activa: la fila sale sin actor.
        Assert.Equal("Sin nombre", activity.GetProperty("actorName").GetString());
        Assert.Equal(JsonValueKind.Null, activity.GetProperty("from").ValueKind);
        Assert.Equal(JsonValueKind.Null, activity.GetProperty("to").ValueKind);
        Assert.Empty(story.GetProperty("allowedActions").EnumerateArray());
    }

    [Fact]
    public async Task ALooseItemStoryHasAQuotedItemWithoutPhase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var reader = CreateReader(factory);

        using var response = await SendAsync(
            reader, HttpMethod.Get, StoryUrl(opened, "HU-4"), evidenceFile: "projects_story_detail_loose_item.json");

        var story = await JsonOfAsync(response);
        Assert.Equal("Capacitación", story.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, story.GetProperty("epicId").ValueKind);
        var quoted = story.GetProperty("quotedItem");
        Assert.Equal("Capacitación", quoted.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, quoted.GetProperty("phaseName").ValueKind);
    }

    [Fact]
    public async Task AStoryOutsideTheProjectIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var reader = CreateReader(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, Modules.Projects.Application.ProjectsPermissions.Read);

        using var missingStory = await SendAsync(
            reader, HttpMethod.Get, $"{ProjectsUrl()}/{opened.ProjectId}/stories/{Guid.CreateVersion7()}", evidenceFile: "projects_story_not_found.json");
        using var missingProject = await SendAsync(
            reader, HttpMethod.Get, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/stories/{opened.Stories["HU-1"]}");
        // En su propia empresa el proyecto no existe: 404. En la ruta de otra empresa, 403 (un 404 confirmaría que el id existe).
        using var otherOwn = await SendAsync(other, HttpMethod.Get, StoryUrl(opened, "HU-1", OtherTenantId));
        using var otherRoute = await SendAsync(other, HttpMethod.Get, StoryUrl(opened, "HU-1"));

        Assert.Equal(HttpStatusCode.NotFound, missingStory.StatusCode);
        Assert.Equal("projects.story.not_found", (await ProblemOfAsync(missingStory)).Code);
        Assert.Equal(HttpStatusCode.NotFound, missingProject.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(missingProject)).Code);
        Assert.Equal(HttpStatusCode.NotFound, otherOwn.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(otherOwn)).Code);
        Assert.Equal(HttpStatusCode.Forbidden, otherRoute.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(otherRoute)).Code);
    }

    // Textos de edición de las pruebas (datos inventados del seed de la tarjeta).
    private const string EditedTitle = "Talleres de descubrimiento";
    private const string EditedDescription = "Como coordinadora quiero agendar los talleres para validar el alcance.";

    private static object EditBody(
        Opened opened,
        Guid? assignee = null,
        Guid? epic = null,
        string title = EditedTitle,
        string? description = EditedDescription,
        object[]? criteria = null) => new
        {
            title,
            description,
            assigneeMemberId = assignee,
            epicId = epic ?? opened.Epics["App móvil"],
            dueDate = "2027-03-15",
            criteria = criteria ?? [new { text = "Agenda enviada al cliente", done = true }, new { text = "Acta firmada", done = false }],
        };

    private static async Task<JsonElement> GetStoryAsync(HttpClient client, Opened opened, string key)
    {
        using var response = await SendAsync(client, HttpMethod.Get, StoryUrl(opened, key));
        return await JsonOfAsync(response);
    }

    [Fact]
    public async Task EditingTheStoryKeepsTheQuotedItemAndLeavesActivity()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        var walter = opened.Setup.Members.Worker;
        using var worker = CreateWorkerClient(factory, walter);
        var before = await GetStoryAsync(worker, opened, "HU-1");

        using var response = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, assignee: walter.MembershipId),
            evidenceFile: "projects_story_updated.json", ifMatch: "\"1\"");

        var story = await JsonOfAsync(response);
        Assert.Equal("\"2\"", response.Headers.ETag?.Tag);
        Assert.Equal(2, story.GetProperty("version").GetInt64());
        Assert.Equal(EditedTitle, story.GetProperty("title").GetString());
        Assert.Equal(EditedDescription, story.GetProperty("description").GetString());
        Assert.Equal(walter.MembershipId, story.GetProperty("assigneeMemberId").GetGuid());
        Assert.Equal("Walter Trabajador", story.GetProperty("assigneeName").GetString());
        Assert.Equal(opened.Epics["App móvil"], story.GetProperty("epicId").GetGuid());
        Assert.Equal("2027-03-15", story.GetProperty("dueDate").GetString());
        var criteria = story.GetProperty("criteria").EnumerateArray().ToList();
        Assert.Equal(["Agenda enviada al cliente", "Acta firmada"], criteria.Select(item => item.GetProperty("text").GetString()));
        Assert.Equal([true, false], criteria.Select(item => item.GetProperty("done").GetBoolean()));
        Assert.All(criteria, item => Assert.NotEqual(Guid.Empty, item.GetProperty("id").GetGuid()));
        // CA-2: el ítem cotizado es la foto del alcance aprobado, idéntica antes y después de editar la historia.
        Assert.Equal(before.GetProperty("quotedItem").GetRawText(), story.GetProperty("quotedItem").GetRawText());
        var activity = story.GetProperty("activity").EnumerateArray().ToList();
        Assert.Equal(["Edited", "Assigned", "Created"], activity.Select(row => row.GetProperty("kind").GetString()));
        Assert.Equal("Walter Trabajador", activity[0].GetProperty("actorName").GetString());
        Assert.NotEqual(default, activity[0].GetProperty("at").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, activity[1].GetProperty("from").ValueKind);
        Assert.Equal("Walter Trabajador", activity[1].GetProperty("to").GetString());
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], story.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.updated", opened.Stories["HU-1"].ToString()));

        // Un segundo PUT con la versión nueva: quita el primer criterio, marca el segundo y suelta al responsable.
        var secondId = criteria[1].GetProperty("id").GetGuid();
        using var second = await SendAsync(
            worker,
            HttpMethod.Put,
            StoryUrl(opened, "HU-1"),
            EditBody(opened, epic: opened.Epics["App móvil"], criteria: [new { id = secondId, text = "Acta firmada", done = true }]),
            ifMatch: "\"2\"");

        var edited = await JsonOfAsync(second);
        Assert.Equal("\"3\"", second.Headers.ETag?.Tag);
        var remaining = Assert.Single(edited.GetProperty("criteria").EnumerateArray());
        Assert.Equal(secondId, remaining.GetProperty("id").GetGuid());
        Assert.Equal("Acta firmada", remaining.GetProperty("text").GetString());
        Assert.True(remaining.GetProperty("done").GetBoolean());
        Assert.Equal(JsonValueKind.Null, edited.GetProperty("assigneeMemberId").ValueKind);
        var latest = edited.GetProperty("activity").EnumerateArray().Take(2).ToList();
        Assert.Equal(["Edited", "Assigned"], latest.Select(row => row.GetProperty("kind").GetString()));
        Assert.Equal("Walter Trabajador", latest[1].GetProperty("from").GetString());
        Assert.Equal(JsonValueKind.Null, latest[1].GetProperty("to").ValueKind);
        Assert.Equal(2, await CountAuditEntriesAsync(factory, "projects.story.updated", opened.Stories["HU-1"].ToString()));
    }

    [Fact]
    public async Task AnAssigneeWithoutWorkNorManageIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var advisor = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, assignee: opened.Setup.Members.Advisor.MembershipId),
            evidenceFile: "projects_story_assignee_not_eligible.json", ifMatch: "\"1\"");
        using var suspended = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, assignee: opened.Setup.Members.Suspended.MembershipId),
            ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, advisor.StatusCode);
        var (code, errors) = await ProblemOfAsync(advisor);
        Assert.Equal("projects.story.assignee_not_eligible", code);
        Assert.Contains("assigneeMemberId", errors.Keys);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, suspended.StatusCode);
        Assert.Equal("projects.story.assignee_not_eligible", (await ProblemOfAsync(suspended)).Code);
        using var read = await SendAsync(worker, HttpMethod.Get, StoryUrl(opened, "HU-1"));
        var story = await JsonOfAsync(read);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        Assert.Equal(JsonValueKind.Null, story.GetProperty("assigneeMemberId").ValueKind);
    }

    [Fact]
    public async Task AnEpicOfAnotherProjectIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var response = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, epic: Guid.CreateVersion7()),
            evidenceFile: "projects_story_epic_not_found.json", ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.story.epic_not_found", code);
        Assert.Contains("epicId", errors.Keys);
        Assert.Equal(opened.Epics["Descubrimiento"], (await GetStoryAsync(worker, opened, "HU-1")).GetProperty("epicId").GetGuid());
    }

    [Fact]
    public async Task TheTitleDescriptionAndCriteriaAreValidated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var response = await SendAsync(
            worker,
            HttpMethod.Put,
            StoryUrl(opened, "HU-1"),
            EditBody(opened, title: "", description: new string('a', 4001), criteria: [new { text = "", done = false }]),
            evidenceFile: "projects_story_validation_failed.json",
            ifMatch: "\"1\"");
        var fiftyOne = Enumerable.Range(0, 51).Select(index => (object)new { text = $"Criterio {index}", done = false }).ToArray();
        using var tooMany = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, criteria: fiftyOne), ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["criteria[0].text", "description", "title"], errors.Keys.Order());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal(["criteria"], (await ProblemOfAsync(tooMany)).Errors.Keys);
    }

    [Fact]
    public async Task AnOldVersionIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var first = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened), ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var stale = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, title: "Otro título"),
            evidenceFile: "projects_story_stale_version.json", ifMatch: "\"1\"");
        using var withoutHeader = await SendAsync(worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, title: "Otro título"));

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal((HttpStatusCode)428, withoutHeader.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(withoutHeader)).Code);
        Assert.Equal(EditedTitle, (await GetStoryAsync(worker, opened, "HU-1")).GetProperty("title").GetString());
    }

    [Fact]
    public async Task SavingWithoutChangesLeavesNoActivity()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        var walter = opened.Setup.Members.Worker;
        using var worker = CreateWorkerClient(factory, walter);
        using var first = await SendAsync(
            worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened, assignee: walter.MembershipId), ifMatch: "\"1\"");
        var current = await JsonOfAsync(first);
        var sameBody = new
        {
            title = current.GetProperty("title").GetString(),
            description = current.GetProperty("description").GetString(),
            assigneeMemberId = current.GetProperty("assigneeMemberId").GetGuid(),
            epicId = current.GetProperty("epicId").GetGuid(),
            dueDate = current.GetProperty("dueDate").GetString(),
            criteria = current.GetProperty("criteria").EnumerateArray()
                .Select(item => new { id = item.GetProperty("id").GetGuid(), text = item.GetProperty("text").GetString(), done = item.GetProperty("done").GetBoolean() })
                .ToArray(),
        };

        using var again = await SendAsync(worker, HttpMethod.Put, StoryUrl(opened, "HU-1"), sameBody, ifMatch: first.Headers.ETag!.Tag);

        var story = await JsonOfAsync(again);
        Assert.Equal(first.Headers.ETag!.Tag, again.Headers.ETag?.Tag);
        Assert.Equal(current.GetProperty("activity").GetRawText(), story.GetProperty("activity").GetRawText());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.updated", opened.Stories["HU-1"].ToString()));
    }

    private static string MoveUrl(Opened opened, string key) => $"{StoryUrl(opened, key)}/move";

    [Fact]
    public async Task MovingToDoneLeavesItThereAndUpdatesTheProgress()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var response = await SendAsync(
            worker, HttpMethod.Post, MoveUrl(opened, "HU-2"), new { column = "Done" },
            evidenceFile: "projects_story_moved_done.json", ifMatch: "\"1\"");

        var story = await JsonOfAsync(response);
        Assert.Equal("Done", story.GetProperty("column").GetString());
        Assert.Equal("\"2\"", response.Headers.ETag?.Tag);
        Assert.Equal(2, story.GetProperty("version").GetInt64());
        var moved = story.GetProperty("activity")[0];
        Assert.Equal("Moved", moved.GetProperty("kind").GetString());
        Assert.Equal("ToDo", moved.GetProperty("from").GetString());
        Assert.Equal("Done", moved.GetProperty("to").GetString());
        Assert.Equal("Walter Trabajador", moved.GetProperty("actorName").GetString());
        using var manager = CreateManager(factory);
        using var board = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{opened.ProjectId}");
        var boardJson = await JsonOfAsync(board);
        Assert.Equal(2, boardJson.GetProperty("version").GetInt64());
        var columns = boardJson.GetProperty("stories").EnumerateArray()
            .ToDictionary(item => item.GetProperty("key").GetString()!, item => item.GetProperty("column").GetString()!);
        Assert.Equal("Done", columns["HU-2"]);
        Assert.Equal(["ToDo", "ToDo", "ToDo"], new[] { columns["HU-1"], columns["HU-3"], columns["HU-4"] });
        using var list = await SendAsync(manager, HttpMethod.Get, ProjectsUrl());
        var item = Assert.Single((await JsonOfAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(1, item.GetProperty("storiesDone").GetInt32());
        Assert.Equal(4, item.GetProperty("storiesTotal").GetInt32());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.moved", opened.Stories["HU-2"].ToString()));
    }

    [Fact]
    public async Task MovingBackwardsIsAllowed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var toDone = await SendAsync(worker, HttpMethod.Post, MoveUrl(opened, "HU-2"), new { column = "Done" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, toDone.StatusCode);

        using var toReview = await SendAsync(worker, HttpMethod.Post, MoveUrl(opened, "HU-2"), new { column = "InReview" }, ifMatch: "\"2\"");
        using var toProgress = await SendAsync(
            worker, HttpMethod.Post, MoveUrl(opened, "HU-2"), new { column = "inprogress" },
            evidenceFile: "projects_story_moved_back.json", ifMatch: "\"3\"");

        var review = await JsonOfAsync(toReview);
        Assert.Equal("InReview", review.GetProperty("column").GetString());
        Assert.Equal("Done", review.GetProperty("activity")[0].GetProperty("from").GetString());
        Assert.Equal("InReview", review.GetProperty("activity")[0].GetProperty("to").GetString());
        var progress = await JsonOfAsync(toProgress);
        Assert.Equal("InProgress", progress.GetProperty("column").GetString());
        Assert.Equal("InReview", progress.GetProperty("activity")[0].GetProperty("from").GetString());
        Assert.Equal("InProgress", progress.GetProperty("activity")[0].GetProperty("to").GetString());
        Assert.Equal(["Moved", "Moved", "Moved", "Created"], progress.GetProperty("activity").EnumerateArray().Select(row => row.GetProperty("kind").GetString()));
        using var manager = CreateManager(factory);
        using var list = await SendAsync(manager, HttpMethod.Get, ProjectsUrl());
        Assert.Equal(0, Assert.Single((await JsonOfAsync(list)).GetProperty("items").EnumerateArray()).GetProperty("storiesDone").GetInt32());
    }

    [Fact]
    public async Task AStaleMoveIs412AndAnUnknownColumnIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var first = await SendAsync(worker, HttpMethod.Post, MoveUrl(opened, "HU-1"), new { column = "InProgress" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var stale = await SendAsync(worker, HttpMethod.Post, MoveUrl(opened, "HU-2"), new { column = "Done" }, ifMatch: "\"1\"");
        using var unknown = await SendAsync(worker, HttpMethod.Post, MoveUrl(opened, "HU-2"), new { column = "Archived" }, ifMatch: "\"2\"");
        using var missing = await SendAsync(worker, HttpMethod.Post, MoveUrl(opened, "HU-2"), new { column = "Done" });
        using var noChange = await SendAsync(worker, HttpMethod.Post, MoveUrl(opened, "HU-1"), new { column = "InProgress" }, ifMatch: "\"2\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        var (code, errors) = await ProblemOfAsync(unknown);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["column"], errors.Keys);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        // Mover a la columna en que ya está no cambia nada: ni versión nueva ni fila.
        Assert.Equal("\"2\"", noChange.Headers.ETag?.Tag);
        Assert.Equal(["Moved", "Created"], (await JsonOfAsync(noChange)).GetProperty("activity").EnumerateArray().Select(row => row.GetProperty("kind").GetString()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.moved", opened.Stories["HU-1"].ToString()));
    }

    [Fact]
    public async Task WithoutProjectsWorkEditingAndMovingAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenProjectAsync(factory);
        using var reader = CreateReader(factory);
        using var manager = CreateManager(factory);

        using var readerMove = await SendAsync(
            reader, HttpMethod.Post, MoveUrl(opened, "HU-1"), new { column = "Done" },
            evidenceFile: "projects_story_move_forbidden.json", ifMatch: "\"1\"");
        using var readerEdit = await SendAsync(reader, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened), ifMatch: "\"1\"");
        using var managerMove = await SendAsync(manager, HttpMethod.Post, MoveUrl(opened, "HU-1"), new { column = "Done" }, ifMatch: "\"1\"");
        using var managerEdit = await SendAsync(manager, HttpMethod.Put, StoryUrl(opened, "HU-1"), EditBody(opened), ifMatch: "\"1\"");

        foreach (var response in new[] { readerMove, readerEdit, managerMove, managerEdit })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var read = await SendAsync(reader, HttpMethod.Get, StoryUrl(opened, "HU-1"));
        var story = await JsonOfAsync(read);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        Assert.Equal("ToDo", story.GetProperty("column").GetString());
        Assert.Equal("Talleres con el cliente", story.GetProperty("title").GetString());
    }
}
