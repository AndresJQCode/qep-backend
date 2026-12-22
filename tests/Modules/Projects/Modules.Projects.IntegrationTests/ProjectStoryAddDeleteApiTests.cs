using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Npgsql;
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
    public async Task ANewStoryInABlankProjectKeepsTheServiceTypeSent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var serviceType = await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        using var lina = CreateManagerMemberClient(factory, members.Lead);
        var url = $"{ProjectsUrl()}/{projectId}/stories";

        using var first = await SendAsync(
            lina, HttpMethod.Post, url, new { title = NewTitle, serviceTypeId = serviceType },
            "projects_story_created_blank.json", "\"1\"");
        using var second = await SendAsync(
            lina, HttpMethod.Post, url, new { title = "Segunda historia", serviceTypeId = serviceType }, ifMatch: "\"2\"");

        var firstStory = await JsonOfAsync(first, HttpStatusCode.Created);
        Assert.Equal("HU-1", firstStory.GetProperty("key").GetString());
        Assert.False(firstStory.GetProperty("outOfScope").GetBoolean());
        Assert.Equal(serviceType, firstStory.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Desarrollo", firstStory.GetProperty("serviceTypeName").GetString());
        Assert.Equal(
            ["title", "serviceTypeId"],
            await ChangedFieldsOfAsync(factory, "projects.story.created", firstStory.GetProperty("id").GetString()!));
        using var detail = await SendAsync(lina, HttpMethod.Get, $"{url}/{firstStory.GetProperty("id").GetGuid()}");
        var reopened = await JsonOfAsync(detail);
        Assert.Equal(serviceType, reopened.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Desarrollo", reopened.GetProperty("serviceTypeName").GetString());
        var secondStory = await JsonOfAsync(second, HttpStatusCode.Created);
        Assert.Equal("HU-2", secondStory.GetProperty("key").GetString());
        Assert.False(secondStory.GetProperty("outOfScope").GetBoolean());
        using var board = await SendAsync(lina, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        var body = await JsonOfAsync(board);
        Assert.Equal(0, body.GetProperty("outOfScopeCount").GetInt32());
        Assert.Equal(["HU-1", "HU-2"], body.GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task ANewStoryInABlankProjectTakesTheDefaultServiceType()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        var support = await SeedServiceTypeAsync(factory, "Soporte", "Soporte mensual", "SRV-SOP", isDefault: true);
        using var lina = CreateManagerMemberClient(factory, members.Lead);

        // El cuerpo es el del frontend viejo, que no envía el tipo.
        using var response = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories", new { title = NewTitle },
            "projects_story_created_blank_default_type.json", "\"1\"");

        var story = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal(support, story.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Soporte", story.GetProperty("serviceTypeName").GetString());
        Assert.Equal(
            ["title", "serviceTypeId"],
            await ChangedFieldsOfAsync(factory, "projects.story.created", story.GetProperty("id").GetString()!));
    }

    [Fact]
    public async Task ABlankProjectWithoutADefaultServiceTypeIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var support = await SeedServiceTypeAsync(factory, "Soporte", "Soporte mensual", "SRV-SOP", isDefault: true);
        using var manager = CreateManager(factory);
        using var archived = await SendAsync(manager, HttpMethod.Post, $"{ProjectsUrl()}/service-types/{support}/archive");
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        using var lina = CreateManagerMemberClient(factory, members.Lead);

        using var response = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories", new { title = NewTitle },
            "projects_story_blank_service_type_required.json", "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.story.service_type_required", code);
        Assert.Equal(["serviceTypeId"], errors.Keys);
        using var board = await SendAsync(lina, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        var body = await JsonOfAsync(board);
        Assert.Equal(1, body.GetProperty("version").GetInt64());
        Assert.Empty(body.GetProperty("stories").EnumerateArray());
    }

    [Fact]
    public async Task AServiceTypeOfAnotherTenantIs422InABlankProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        await SeedServiceTypeAsync(factory, "Soporte", "Soporte mensual", "SRV-SOP", isDefault: true);
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId,
            ProjectsPermissions.Read, ProjectsPermissions.Manage, "catalog.product.read", "catalog.product.manage");
        var otherProduct = await CreateCatalogProductAsync(outsider, "Desarrollo ajeno", "SRV-AJE", "Service", tenantId: OtherTenantId);
        using var otherType = await SendAsync(
            outsider, HttpMethod.Post, $"{ProjectsUrl(OtherTenantId)}/service-types",
            new { name = "Ajeno", variantId = otherProduct.Variants[0].Id, isDefault = false });
        Assert.Equal(HttpStatusCode.Created, otherType.StatusCode);
        var foreignId = JsonDocument.Parse(await BodyAsync(otherType)).RootElement.GetProperty("id").GetGuid();
        using var lina = CreateManagerMemberClient(factory, members.Lead);

        // Hay un tipo por defecto en la empresa, pero el que se envió no es suyo: no se cae a él.
        using var response = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories", new { title = NewTitle, serviceTypeId = foreignId },
            "projects_story_blank_service_type_not_found.json", "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.story.service_type_not_found", code);
        Assert.Equal(["serviceTypeId"], errors.Keys);
        using var board = await SendAsync(lina, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        Assert.Empty((await JsonOfAsync(board)).GetProperty("stories").EnumerateArray());
    }

    private static async Task<string[]> ChangedFieldsOfAsync(QepApiFactory factory, string action, string resourceId)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var query = new NpgsqlCommand(
            "SELECT changed_fields::text FROM audit.entries WHERE action = @action AND resource_id = @resourceId", connection);
        query.Parameters.AddWithValue("action", action);
        query.Parameters.AddWithValue("resourceId", resourceId);
        var json = (string)(await query.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        return JsonSerializer.Deserialize<string[]>(json)!;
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
    public async Task AnotherCompanyInTheRouteGets403NeverTheProjectLookup()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        using var other = CreateClient(
            factory, OtherSubjectId, OtherTenantId, Modules.Projects.Application.ProjectsPermissions.Read, Modules.Projects.Application.ProjectsPermissions.Manage);
        var body = new { title = NewTitle, serviceTypeId = opened.DevelopmentType };

        // En la ruta de otra empresa, 403 y nunca 404: un 404 confirmaría que el proyecto existe en otra empresa.
        using var create = await SendAsync(other, HttpMethod.Post, opened.StoriesUrl, body, ifMatch: "\"1\"");
        using var delete = await SendAsync(other, HttpMethod.Delete, opened.StoryUrl("HU-1"), ifMatch: "\"1\"");

        foreach (var response in new[] { create, delete })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", (await ProblemOfAsync(response)).Code);
        }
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

        // Borrar: el lector y el trabajador tampoco; la historia agregada sigue ahí.
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var added = await AddStoryAsync(lina, opened, 1);
        var addedUrl = $"{opened.StoriesUrl}/{added.GetProperty("id").GetGuid()}";
        using var deleteAsReader = await SendAsync(reader, HttpMethod.Delete, addedUrl, ifMatch: "\"2\"");
        using var deleteAsWorker = await SendAsync(worker, HttpMethod.Delete, addedUrl, ifMatch: "\"2\"");

        Assert.Equal(HttpStatusCode.Forbidden, deleteAsReader.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deleteAsWorker.StatusCode);
        Assert.Contains(
            (await opened.GetBoardAsync(lina)).GetProperty("stories").EnumerateArray(),
            story => story.GetProperty("key").GetString() == "HU-5");
    }

    private static async Task<JsonElement> AddStoryAsync(HttpClient client, OpenedBoard opened, long version, string? evidenceFile = null) =>
        await JsonOfAsync(
            await SendAsync(
                client, HttpMethod.Post, opened.StoriesUrl, new { title = NewTitle, serviceTypeId = opened.DevelopmentType }, evidenceFile,
                $"\"{version}\""),
            HttpStatusCode.Created);

    [Fact]
    public async Task DeletingAScopeStoryIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina, HttpMethod.Delete, opened.StoryUrl("HU-1"), evidenceFile: "projects_story_delete_from_quoted_scope.json", ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("projects.story.from_quoted_scope", (await ProblemOfAsync(response)).Code);
        var board = await opened.GetBoardAsync(lina);
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Contains(board.GetProperty("stories").EnumerateArray(), story => story.GetProperty("key").GetString() == "HU-1");
    }

    [Fact]
    public async Task DeletingAStoryWithTimeIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        var added = await AddStoryAsync(lina, opened, 1);
        var storyId = added.GetProperty("id").GetGuid();
        opened.Stories["HU-5"] = storyId;
        // Un registro real por la ruta: registrar tiempo no sube la versión del proyecto, que sigue en 2.
        using var logged = await LogTimeAsync(walter, opened, "HU-5", new { date = "2026-01-02", minutes = 30 });
        Assert.Equal(HttpStatusCode.Created, logged.StatusCode);

        using var response = await SendAsync(
            lina, HttpMethod.Delete, $"{opened.StoriesUrl}/{storyId}", evidenceFile: "projects_story_delete_has_time.json", ifMatch: "\"2\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("projects.story.has_time", (await ProblemOfAsync(response)).Code);
        var board = await opened.GetBoardAsync(lina);
        Assert.Equal(2, board.GetProperty("version").GetInt64());
        Assert.Contains(board.GetProperty("stories").EnumerateArray(), story => story.GetProperty("key").GetString() == "HU-5");
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.story.deleted", storyId.ToString()));
    }

    [Fact]
    public async Task DeletingAnAddedStoryNeverReusesItsKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var added = await AddStoryAsync(lina, opened, 1);
        var storyId = added.GetProperty("id").GetGuid();
        Assert.Equal("HU-5", added.GetProperty("key").GetString());

        using var deleted = await SendAsync(
            lina, HttpMethod.Delete, $"{opened.StoriesUrl}/{storyId}", evidenceFile: "projects_story_deleted.json",
            ifMatch: $"\"{added.GetProperty("version").GetInt64()}\"");

        var board = await JsonOfAsync(deleted);
        Assert.DoesNotContain(board.GetProperty("stories").EnumerateArray(), story => story.GetProperty("key").GetString() == "HU-5");
        Assert.Equal(4, board.GetProperty("stories").GetArrayLength());
        Assert.Equal(0, board.GetProperty("outOfScopeCount").GetInt32());
        Assert.Equal(3, board.GetProperty("version").GetInt64());
        using var gone = await SendAsync(lina, HttpMethod.Get, $"{opened.StoriesUrl}/{storyId}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal("projects.story.not_found", (await ProblemOfAsync(gone)).Code);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.deleted", storyId.ToString()));

        var next = await AddStoryAsync(lina, opened, 3, "projects_story_created_after_delete.json");
        Assert.Equal("HU-6", next.GetProperty("key").GetString());
    }

    [Fact]
    public async Task AnyStoryOfABlankProjectWithoutTimeCanBeDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var serviceType = await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        using var lina = CreateManagerMemberClient(factory, members.Lead);
        var url = $"{ProjectsUrl()}/{projectId}/stories";
        using var created = await SendAsync(lina, HttpMethod.Post, url, new { title = NewTitle, serviceTypeId = serviceType }, ifMatch: "\"1\"");
        var storyId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        using var deleted = await SendAsync(lina, HttpMethod.Delete, $"{url}/{storyId}", ifMatch: "\"2\"");

        var board = await JsonOfAsync(deleted);
        Assert.Empty(board.GetProperty("stories").EnumerateArray());
        Assert.Equal(3, board.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task TheDetailOffersDeleteOnlyForAnAddedStoryWithoutTime()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        var added = await AddStoryAsync(lina, opened, 1);
        var addedUrl = $"{opened.StoriesUrl}/{added.GetProperty("id").GetGuid()}";

        using var addedDetail = await SendAsync(lina, HttpMethod.Get, addedUrl, evidenceFile: "projects_story_detail_out_of_scope.json");
        using var scopeDetail = await SendAsync(lina, HttpMethod.Get, opened.StoryUrl("HU-1"));
        using var workerDetail = await SendAsync(worker, HttpMethod.Get, addedUrl);
        opened.Stories["HU-5"] = added.GetProperty("id").GetGuid();
        using var logged = await LogTimeAsync(worker, opened, "HU-5", new { date = "2026-01-02", minutes = 30 });
        Assert.Equal(HttpStatusCode.Created, logged.StatusCode);
        using var withTime = await SendAsync(lina, HttpMethod.Get, addedUrl);

        static string[] ActionsOf(JsonElement story) =>
            story.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!).ToArray();
        Assert.Equal(["DeleteStory"], ActionsOf(await JsonOfAsync(addedDetail)));
        Assert.Empty(ActionsOf(await JsonOfAsync(scopeDetail)));
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], ActionsOf(await JsonOfAsync(workerDetail)));
        Assert.Empty(ActionsOf(await JsonOfAsync(withTime)));
    }
}
