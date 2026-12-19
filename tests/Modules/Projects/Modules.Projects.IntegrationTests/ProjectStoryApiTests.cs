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
}
