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

    /// <summary>Un proyecto en blanco por <c>POST /projects</c> (la ruta real), con el cliente que el seed ya creó por la API de Clientes.</summary>
    private static async Task<Guid> CreateBlankAsync(QepApiFactory factory, OpenedBoard opened)
    {
        using var manager = CreateManager(factory);
        using var response = await CreateBlankProjectAsync(
            manager,
            new { name = "Proyecto en blanco", customerId = opened.Setup.CustomerId, responsibleMemberId = opened.Setup.Members.Worker.MembershipId });
        return (await JsonOfAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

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
            ["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"], ActionsOf(await JsonOfAsync(asManager)));
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], ActionsOf(await JsonOfAsync(asWorker)));
    }

    [Fact]
    public async Task ABlankProjectHasNoAvailableOptionalPhases()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        var blankId = await CreateBlankAsync(factory, opened);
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

    private static async Task AssertBoardIsAsOpenedAsync(OpenedBoard opened, HttpClient client, int epics, int stories, long version)
    {
        var board = await opened.GetBoardAsync(client);
        Assert.Equal(epics, board.GetProperty("epics").GetArrayLength());
        Assert.Equal(stories, board.GetProperty("stories").GetArrayLength());
        Assert.Equal(version, board.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task AddingItTwiceIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var first = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var again = await SendAsync(
            lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), evidenceFile: "projects_optional_phase_already_added.json", ifMatch: "\"2\"");
        using var acceptedAtApproval = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, MobilePhase), ifMatch: "\"2\"");

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("projects.project.phase_already_added", (await ProblemOfAsync(again)).Code);
        Assert.Equal(HttpStatusCode.Conflict, acceptedAtApproval.StatusCode);
        Assert.Equal("projects.project.phase_already_added", (await ProblemOfAsync(acceptedAtApproval)).Code);
        await AssertBoardIsAsOpenedAsync(opened, lina, 3, 5, 2);
    }

    // Tarjeta 812: con un estimado que no se puede calcular en otra parte del alcance, la fase no queda a medias: 500 sin guardar, así que el
    // reintento vuelve a dar 500 y no 409.
    [Fact]
    public async Task APhaseOnAScopeWhoseEstimateOverflowsIsNotSaved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        await ExecuteSqlAsync(
            factory,
            $$$"""
            UPDATE projects.projects SET quoted_scope = jsonb_set(quoted_scope, '{{items,0,estimates,0,hours}}', '40000000')
            WHERE id = '{{{opened.ProjectId}}}'
            """);

        using var first = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), ifMatch: "\"1\"");
        using var again = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.InternalServerError, first.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, again.StatusCode);
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.project.optional_phase_added", opened.ProjectId.ToString()));
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(TenantId), opened.ProjectId, TestContext.Current.CancellationToken);
        Assert.Equal((2, 4, 1L), (project!.Epics.Count, project.Stories.Count, project.Version));
    }

    [Fact]
    public async Task AMandatoryOrUnknownPhaseIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var mandatory = await SendAsync(
            lina, HttpMethod.Post, AddUrl(opened, DiscoveryPhase), evidenceFile: "projects_optional_phase_not_optional.json", ifMatch: "\"1\"");
        using var unknown = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, Guid.CreateVersion7()), ifMatch: "\"1\"");
        using var anItem = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, ConnectorItem), ifMatch: "\"1\"");

        foreach (var response in new[] { mandatory, unknown, anItem })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("projects.project.phase_not_optional", (await ProblemOfAsync(response)).Code);
        }

        await AssertBoardIsAsOpenedAsync(opened, lina, 2, 4, 1);
    }

    [Fact]
    public async Task InABlankProjectNoPhaseIsOptional()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        var blankId = await CreateBlankAsync(factory, opened);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await SendAsync(
            lina,
            HttpMethod.Post,
            $"{ProjectsUrl()}/{blankId}/optional-phases/{IntegrationsPhase}",
            evidenceFile: "projects_optional_phase_blank_not_optional.json",
            ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("projects.project.phase_not_optional", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task WithoutProjectsManageItIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var manager = CreateManager(factory);

        using var worker = await SendAsync(
            walter, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), evidenceFile: "projects_optional_phase_forbidden.json", ifMatch: "\"1\"");
        using var otherTenant = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl(OtherTenantId)}/{opened.ProjectId}/optional-phases/{IntegrationsPhase}",
            ifMatch: "\"1\"");

        // La política de la ruta corta a quien no gestiona y a quien pide la ruta de otra empresa antes del handler: 403 (nunca 404), sin
        // cuerpo. El código authorization.denied del handler lo cubre AddProjectOptionalPhaseHandlerTests.
        Assert.Equal(HttpStatusCode.Forbidden, worker.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);

        await AssertBoardIsAsOpenedAsync(opened, manager, 2, 4, 1);
    }

    [Fact]
    public async Task AStaleIfMatchIs412AndAMissingOneIs428()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var stale = await SendAsync(
            lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), evidenceFile: "projects_optional_phase_stale_version.json", ifMatch: "\"2\"");
        using var withoutHeader = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase));
        using var unknownProject = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/optional-phases/{IntegrationsPhase}", ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal((HttpStatusCode)428, withoutHeader.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(withoutHeader)).Code);
        Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(unknownProject)).Code);
        await AssertBoardIsAsOpenedAsync(opened, lina, 2, 4, 1);
    }

    [Fact]
    public async Task TwoAdditionsAtOnceLeaveOnePhase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        var responses = await Task.WhenAll(
            SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), ifMatch: "\"1\""),
            SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), ifMatch: "\"1\""));
        using var one = responses[0];
        using var two = responses[1];

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.Created, HttpStatusCode.PreconditionFailed], responses);
        var board = await opened.GetBoardAsync(lina);
        Assert.Single(board.GetProperty("epics").EnumerateArray(), epic => epic.GetProperty("name").GetString() == "Integraciones");
        Assert.Single(board.GetProperty("stories").EnumerateArray(), story => story.GetProperty("key").GetString() == "HU-5");
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.optional_phase_added", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task TheQuotedScopeShowsTheAddedPhase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var reader = CreateReader(factory);
        using var added = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);

        using var response = await SendAsync(
            reader, HttpMethod.Get, $"{opened.BoardUrl}/quoted-scope", evidenceFile: "projects_quoted_scope_with_added_phase.json");

        var raw = await BodyAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scope = JsonDocument.Parse(raw).RootElement;
        var phases = scope.GetProperty("phases").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], phases.Select(phase => phase.GetProperty("name").GetString()));
        Assert.Equal([false, true, true], phases.Select(phase => phase.GetProperty("optional").GetBoolean()));
        Assert.Equal([true, true, true], phases.Select(phase => phase.GetProperty("accepted").GetBoolean()));
        var connector = Assert.Single(phases[2].GetProperty("items").EnumerateArray());
        Assert.Equal("Conector con el ERP", connector.GetProperty("text").GetString());
        Assert.Equal(8m, Assert.Single(connector.GetProperty("estimates").EnumerateArray()).GetProperty("hours").GetDecimal());
        Assert.Equal(
            ["Talleres con el cliente", "Mapa de procesos"],
            phases[0].GetProperty("items").EnumerateArray().Select(item => item.GetProperty("text").GetString()));
        Assert.Equal("App iOS y Android", Assert.Single(phases[1].GetProperty("items").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal("Capacitación", Assert.Single(scope.GetProperty("items").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal("El cliente aporta el contenido.", scope.GetProperty("assumptions").GetString());
        Assert.Equal("No incluye hosting.", scope.GetProperty("exclusions").GetString());
        Assert.DoesNotContain("1234567", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("7654321", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheQuotationAndItsApprovalDoNotChange()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var quotationUrl = $"{ProjectsUrl()}/quotations/{opened.Setup.Quotation.Id}";
        using var beforeResponse = await SendAsync(opened.Setup.Lead, HttpMethod.Get, quotationUrl);
        var before = await BodyAsync(beforeResponse);

        using var added = await SendAsync(lina, HttpMethod.Post, AddUrl(opened, IntegrationsPhase), ifMatch: "\"1\"");
        using var afterResponse = await SendAsync(opened.Setup.Lead, HttpMethod.Get, quotationUrl);
        var after = await BodyAsync(afterResponse);

        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Equal(HttpStatusCode.OK, afterResponse.StatusCode);
        Assert.Equal(before, after);
        var quotation = JsonDocument.Parse(after).RootElement;
        Assert.Equal("Approved", quotation.GetProperty("status").GetString());
        Assert.Equal(
            [MobilePhase],
            quotation.GetProperty("approval").GetProperty("acceptedOptionalPhaseIds").EnumerateArray().Select(id => id.GetGuid()));
    }
}
