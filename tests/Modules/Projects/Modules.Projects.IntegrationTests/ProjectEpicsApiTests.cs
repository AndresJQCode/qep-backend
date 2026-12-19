using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19 (historia nueva fuera del alcance, borrar y épicas), paso 6: crear y renombrar épicas. Los esperados son los
/// literales del seed («Descubrimiento», «App móvil», «Soporte posterior», «App móvil y tablet»).</summary>
public sealed class ProjectEpicsApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    [Fact]
    public async Task ANewEpicGoesLast()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte posterior" }, "projects_epic_created.json", "\"1\"");

        var board = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/tenants/{TenantId}/projects/{opened.ProjectId}", response.Headers.Location?.OriginalString);
        var epics = board.GetProperty("epics").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil", "Soporte posterior"], epics.Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal([1, 2, 3], epics.Select(epic => epic.GetProperty("position").GetInt32()));
        Assert.Equal(JsonValueKind.Null, epics[2].GetProperty("sourcePhaseId").ValueKind);
        Assert.Equal(2, board.GetProperty("version").GetInt64());
        var epicId = epics[2].GetProperty("id").GetGuid();
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.epic.created", epicId.ToString()));

        // Una historia nueva en esa épica.
        using var story = await SendAsync(
            lina,
            HttpMethod.Post,
            opened.StoriesUrl,
            new { title = "Integración con la pasarela de pagos", epicId, serviceTypeId = opened.DevelopmentType },
            ifMatch: "\"2\"");
        Assert.Equal(epicId, (await JsonOfAsync(story, HttpStatusCode.Created)).GetProperty("epicId").GetGuid());
    }

    [Fact]
    public async Task RenamingAnEpicKeepsItsPlace()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var epicUrl = $"{opened.EpicsUrl}/{opened.Epics["App móvil"]}";

        using var renamed = await SendAsync(
            lina, HttpMethod.Put, epicUrl, new { name = "App móvil y tablet" }, "projects_epic_renamed.json", "\"1\"");

        var board = await JsonOfAsync(renamed);
        var epics = board.GetProperty("epics").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil y tablet"], epics.Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal([1, 2], epics.Select(epic => epic.GetProperty("position").GetInt32()));
        Assert.Equal(opened.Epics["App móvil"], epics[1].GetProperty("id").GetGuid());
        Assert.Equal(2, board.GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.epic.renamed", opened.Epics["App móvil"].ToString()));

        // El mismo nombre (con espacios de borde) no cambia nada: ni versión ni auditoría.
        using var same = await SendAsync(lina, HttpMethod.Put, epicUrl, new { name = "  App móvil y tablet  " }, ifMatch: "\"2\"");

        var unchanged = await JsonOfAsync(same);
        Assert.Equal(2, unchanged.GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.epic.renamed", opened.Epics["App móvil"].ToString()));
    }

    [Fact]
    public async Task AnUnknownEpicIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina, HttpMethod.Put, $"{opened.EpicsUrl}/{Guid.CreateVersion7()}", new { name = "Soporte posterior" },
            "projects_epic_not_found.json", "\"1\"");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("projects.epic.not_found", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task TheEpicNameIsValidated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var empty = await SendAsync(
            lina, HttpMethod.Post, opened.EpicsUrl, new { name = "" }, "projects_epic_validation_failed.json", "\"1\"");
        using var tooLong = await SendAsync(
            lina, HttpMethod.Put, $"{opened.EpicsUrl}/{opened.Epics["App móvil"]}", new { name = new string('a', 201) }, ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        var (code, errors) = await ProblemOfAsync(empty);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["name"], errors.Keys);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal(["name"], (await ProblemOfAsync(tooLong)).Errors.Keys);
        Assert.Equal(1, (await opened.GetBoardAsync(lina)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task AnOldVersionIs412AndNoIfMatchIs428()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var first = await SendAsync(lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte posterior" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var stale = await SendAsync(lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Otra épica" }, ifMatch: "\"1\"");
        using var staleRename = await SendAsync(
            lina, HttpMethod.Put, $"{opened.EpicsUrl}/{opened.Epics["App móvil"]}", new { name = "Otro nombre" }, ifMatch: "\"1\"");
        using var withoutHeader = await SendAsync(lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Otra épica" });

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleRename.StatusCode);
        Assert.Equal((HttpStatusCode)428, withoutHeader.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(withoutHeader)).Code);
        Assert.Equal(3, (await opened.GetBoardAsync(lina)).GetProperty("epics").GetArrayLength());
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

        // En la ruta de otra empresa, 403 y nunca 404: un 404 confirmaría que el proyecto existe en otra empresa.
        using var create = await SendAsync(other, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte posterior" }, ifMatch: "\"1\"");
        using var rename = await SendAsync(
            other, HttpMethod.Put, $"{opened.EpicsUrl}/{opened.Epics["App móvil"]}", new { name = "Otro nombre" }, ifMatch: "\"1\"");

        foreach (var response in new[] { create, rename })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", (await ProblemOfAsync(response)).Code);
        }
    }

    [Fact]
    public async Task WithoutProjectsManageEpicsAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var reader = CreateReader(factory);
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        var epicUrl = $"{opened.EpicsUrl}/{opened.Epics["App móvil"]}";

        using var createAsReader = await SendAsync(reader, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte posterior" }, ifMatch: "\"1\"");
        using var createAsWorker = await SendAsync(
            worker, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte posterior" }, "projects_epic_forbidden.json", "\"1\"");
        using var renameAsReader = await SendAsync(reader, HttpMethod.Put, epicUrl, new { name = "Otro nombre" }, ifMatch: "\"1\"");
        using var renameAsWorker = await SendAsync(worker, HttpMethod.Put, epicUrl, new { name = "Otro nombre" }, ifMatch: "\"1\"");

        foreach (var response in new[] { createAsReader, createAsWorker, renameAsReader, renameAsWorker })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        var board = await opened.GetBoardAsync(reader);
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Equal(["Descubrimiento", "App móvil"], board.GetProperty("epics").EnumerateArray().Select(epic => epic.GetProperty("name").GetString()));
    }
}
