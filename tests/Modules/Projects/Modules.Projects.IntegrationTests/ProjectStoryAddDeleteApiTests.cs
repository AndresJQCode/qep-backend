using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>El proyecto del seed ya creado por <c>POST /from-quotation</c>, con las claves HU-n y los nombres de épica resueltos a ids, y el
/// tipo de servicio «Desarrollo» real. Lo comparten las pruebas de crear y borrar historias y las de épicas.</summary>
internal sealed record OpenedBoard(
    Setup Setup,
    Guid ProjectId,
    Guid DevelopmentType,
    Dictionary<string, Guid> Stories,
    Dictionary<string, Guid> Epics) : IDisposable
{
    public void Dispose() => Setup.Dispose();

    public string BoardUrl => $"{ProjectsUrl()}/{ProjectId}";

    public string StoriesUrl => $"{BoardUrl}/stories";

    public string StoryUrl(string key) => $"{StoriesUrl}/{Stories[key]}";

    public string EpicsUrl => $"{BoardUrl}/epics";

    public static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public static async Task<OpenedBoard> OpenAsync(QepApiFactory factory)
    {
        var setup = await SetUpApprovedAsync(factory);
        var developmentType = await SeedRoleAndServiceTypeAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        return new OpenedBoard(
            setup,
            board.GetProperty("id").GetGuid(),
            developmentType,
            board.GetProperty("stories").EnumerateArray().ToDictionary(story => story.GetProperty("key").GetString()!, story => story.GetProperty("id").GetGuid()),
            board.GetProperty("epics").EnumerateArray().ToDictionary(epic => epic.GetProperty("name").GetString()!, epic => epic.GetProperty("id").GetGuid()));
    }

    public async Task<JsonElement> GetBoardAsync(HttpClient client)
    {
        using var response = await SendAsync(client, HttpMethod.Get, BoardUrl);
        return await JsonOfAsync(response);
    }
}

/// <summary>Spec 2026-12-19 (historia nueva fuera del alcance, borrar y épicas), pasos 4 y 5. Los esperados son los literales del seed de
/// <see cref="ProjectsQuotationSeed"/> (HU-5, HU-6, nombres).</summary>
public sealed class ProjectStoryAddDeleteApiTests
{
    private const string NewTitle = "Integración con la pasarela de pagos";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    [Fact]
    public async Task AnOutOfScopeStoryWithoutServiceTypeIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = NewTitle }, "projects_story_service_type_required.json", "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.story.service_type_required", code);
        Assert.Equal(["serviceTypeId"], errors.Keys);
        var board = await opened.GetBoardAsync(lina);
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Equal(4, board.GetProperty("stories").GetArrayLength());
    }

    [Fact]
    public async Task AnUnknownOrArchivedServiceTypeIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var mobileType = await SeedServiceTypeAsync(factory, "Desarrollo móvil", "Desarrollo móvil a la medida", "SRV-MOV");
        using var manager = CreateManager(factory);
        using var archived = await SendAsync(manager, HttpMethod.Post, $"{ProjectsUrl()}/service-types/{mobileType}/archive");
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);

        using var unknown = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = NewTitle, serviceTypeId = Guid.CreateVersion7() },
            "projects_story_service_type_not_found.json", "\"1\"");
        using var archivedType = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = NewTitle, serviceTypeId = mobileType }, ifMatch: "\"1\"");

        foreach (var response in new[] { unknown, archivedType })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("projects.story.service_type_not_found", code);
            Assert.Equal(["serviceTypeId"], errors.Keys);
        }

        Assert.Equal(4, (await opened.GetBoardAsync(lina)).GetProperty("stories").GetArrayLength());
    }

    [Fact]
    public async Task ANewStoryInAQuotationProjectIsOutOfScopeAndCounted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina,
            HttpMethod.Post,
            opened.StoriesUrl,
            new { title = NewTitle, epicId = opened.Epics["App móvil"], serviceTypeId = opened.DevelopmentType },
            "projects_story_created_out_of_scope.json",
            "\"1\"");

        var story = await JsonOfAsync(response, HttpStatusCode.Created);
        var storyId = story.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/tenants/{TenantId}/projects/{opened.ProjectId}/stories/{storyId}", response.Headers.Location?.OriginalString);
        Assert.Equal("\"2\"", response.Headers.ETag?.Tag);
        Assert.Equal("HU-5", story.GetProperty("key").GetString());
        Assert.Equal(NewTitle, story.GetProperty("title").GetString());
        Assert.Equal("ToDo", story.GetProperty("column").GetString());
        Assert.Equal(opened.Epics["App móvil"], story.GetProperty("epicId").GetGuid());
        Assert.True(story.GetProperty("outOfScope").GetBoolean());
        Assert.Equal(opened.DevelopmentType, story.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Desarrollo", story.GetProperty("serviceTypeName").GetString());
        Assert.Equal(JsonValueKind.Null, story.GetProperty("quotedItem").ValueKind);
        var activity = Assert.Single(story.GetProperty("activity").EnumerateArray());
        Assert.Equal("Created", activity.GetProperty("kind").GetString());
        Assert.Equal("Lina Líder", activity.GetProperty("actorName").GetString());
        Assert.Equal(2, story.GetProperty("version").GetInt64());
        var board = await opened.GetBoardAsync(lina);
        Assert.Equal(1, board.GetProperty("outOfScopeCount").GetInt32());
        var added = board.GetProperty("stories").EnumerateArray().Single(candidate => candidate.GetProperty("key").GetString() == "HU-5");
        Assert.True(added.GetProperty("outOfScope").GetBoolean());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.created", storyId.ToString()));
    }

    [Fact]
    public async Task ANewStoryInABlankProjectHasNoMarkNorServiceType()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        using var lina = CreateManagerMemberClient(factory, members.Lead);
        var url = $"{ProjectsUrl()}/{projectId}/stories";

        // Un tipo de servicio inventado se ignora: en un proyecto en blanco no se mira.
        using var first = await SendAsync(
            lina, HttpMethod.Post, url, new { title = NewTitle, serviceTypeId = Guid.CreateVersion7() },
            "projects_story_created_blank.json", "\"1\"");
        using var second = await SendAsync(lina, HttpMethod.Post, url, new { title = "Segunda historia" }, ifMatch: "\"2\"");

        var firstStory = await JsonOfAsync(first, HttpStatusCode.Created);
        Assert.Equal("HU-1", firstStory.GetProperty("key").GetString());
        Assert.False(firstStory.GetProperty("outOfScope").GetBoolean());
        Assert.Equal(JsonValueKind.Null, firstStory.GetProperty("serviceTypeId").ValueKind);
        Assert.Equal(JsonValueKind.Null, firstStory.GetProperty("serviceTypeName").ValueKind);
        var secondStory = await JsonOfAsync(second, HttpStatusCode.Created);
        Assert.Equal("HU-2", secondStory.GetProperty("key").GetString());
        Assert.False(secondStory.GetProperty("outOfScope").GetBoolean());
        using var board = await SendAsync(lina, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        var body = await JsonOfAsync(board);
        Assert.Equal(0, body.GetProperty("outOfScopeCount").GetInt32());
        Assert.Equal(["HU-1", "HU-2"], body.GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task TheTitleAndTheEpicAreValidated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var emptyTitle = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = "", serviceTypeId = opened.DevelopmentType },
            "projects_story_create_validation_failed.json", "\"1\"");
        using var strangeEpic = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, new { title = NewTitle, epicId = Guid.CreateVersion7(), serviceTypeId = opened.DevelopmentType },
            ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, emptyTitle.StatusCode);
        var (code, errors) = await ProblemOfAsync(emptyTitle);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["title"], errors.Keys);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, strangeEpic.StatusCode);
        var (epicCode, epicErrors) = await ProblemOfAsync(strangeEpic);
        Assert.Equal("projects.story.epic_not_found", epicCode);
        Assert.Contains("epicId", epicErrors.Keys);
        Assert.Equal(4, (await opened.GetBoardAsync(lina)).GetProperty("stories").GetArrayLength());
    }

    [Fact]
    public async Task AnOldVersionIs412AndNoIfMatchIs428()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var body = new { title = NewTitle, serviceTypeId = opened.DevelopmentType };
        using var first = await SendAsync(lina, HttpMethod.Post, opened.StoriesUrl, body, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var stale = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl, body, "projects_story_create_stale_version.json", "\"1\"");
        using var withoutHeader = await SendAsync(lina, HttpMethod.Post, opened.StoriesUrl, body);

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal((HttpStatusCode)428, withoutHeader.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(withoutHeader)).Code);
        Assert.Equal(5, (await opened.GetBoardAsync(lina)).GetProperty("stories").GetArrayLength());
    }

    [Fact]
    public async Task WithoutProjectsManageCreatingAndDeletingAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var reader = CreateReader(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        // Gestiona pero su sujeto no tiene membresía activa: no hay a quién atribuir la creación.
        using var withoutMembership = CreateManager(factory);
        var body = new { title = NewTitle, serviceTypeId = opened.DevelopmentType };

        using var asReader = await SendAsync(reader, HttpMethod.Post, opened.StoriesUrl, body, ifMatch: "\"1\"");
        using var asWorker = await SendAsync(
            worker, HttpMethod.Post, opened.StoriesUrl, body, "projects_story_create_forbidden.json", "\"1\"");
        using var asManagerWithoutMembership = await SendAsync(withoutMembership, HttpMethod.Post, opened.StoriesUrl, body, ifMatch: "\"1\"");

        // La política frena al lector y al trabajador antes del handler (403 sin cuerpo); al gerente sin membresía lo frena el handler.
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asWorker.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asManagerWithoutMembership.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(asManagerWithoutMembership)).Code);

        var board = await opened.GetBoardAsync(withoutMembership);
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Equal(4, board.GetProperty("stories").GetArrayLength());
    }
}
