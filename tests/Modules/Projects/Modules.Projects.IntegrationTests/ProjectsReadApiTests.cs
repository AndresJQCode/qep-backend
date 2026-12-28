using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19, pasos 7 a 9: la lista, el tablero y el alcance cotizado. Los esperados son los literales del seed de
/// <see cref="ProjectsQuotationSeed"/>.</summary>
public sealed class ProjectsReadApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Crea el proyecto de la cotización con «Walter Trabajador» como responsable y devuelve el tablero tal como respondió.</summary>
    private static async Task<JsonElement> CreateProjectAsync(HttpClient manager, Setup setup, Guid? quotationId = null)
    {
        using var response = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = quotationId ?? setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        return await JsonOfAsync(response, HttpStatusCode.Created);
    }

    [Fact]
    public async Task TheListShowsTheProjectAndTheApprovedQuotationsWithoutProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var second = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveAsync(factory, second.Id);
        var draft = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await CreateProjectAsync(manager, setup);

        using var response = await SendAsync(manager, HttpMethod.Get, ProjectsUrl(), evidenceFile: "projects_list_manager.json");

        var body = await JsonOfAsync(response);
        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal("Portal de pacientes", item.GetProperty("name").GetString());
        Assert.Equal("Verde Esencial S.A.S.", item.GetProperty("customerName").GetString());
        Assert.Equal(setup.Quotation.Id, item.GetProperty("quotationId").GetGuid());
        Assert.Equal(setup.Quotation.Number, item.GetProperty("quotationNumber").GetString());
        Assert.Equal("Walter Trabajador", item.GetProperty("responsibleName").GetString());
        Assert.Equal("Active", item.GetProperty("status").GetString());
        Assert.Equal(0, item.GetProperty("storiesDone").GetInt32());
        Assert.Equal(4, item.GetProperty("storiesTotal").GetInt32());
        Assert.Equal(2, item.GetProperty("epicsTotal").GetInt32());
        // Sólo la segunda aprobada: ni la que ya tiene proyecto ni la que sigue en borrador.
        var waiting = Assert.Single(body.GetProperty("quotationsWithoutProject").EnumerateArray());
        Assert.Equal(second.Id, waiting.GetProperty("id").GetGuid());
        Assert.Equal(second.Number, waiting.GetProperty("number").GetString());
        Assert.Equal("Portal de pacientes", waiting.GetProperty("name").GetString());
        Assert.Equal("Verde Esencial S.A.S.", waiting.GetProperty("customerName").GetString());
        Assert.NotEqual(draft.Id, waiting.GetProperty("id").GetGuid());
    }

    // Tarjeta 812: una cotización aprobada con un jsonb que no se puede leer no tumba la lista de quien gestiona; sale de su bloque.
    [Fact]
    public async Task AnUnreadableApprovedQuotationIsLeftOutOfTheListInsteadOfBreakingIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        var broken = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveAsync(factory, broken.Id);
        var newest = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveAsync(factory, newest.Id);
        await ExecuteSqlAsync(
            factory,
            $$$"""
            UPDATE quotations.quotations SET project_plan_pricing = jsonb_set(project_plan_pricing, '{{billingMode}}', '"Weekly"')
            WHERE id = '{{{broken.Id}}}'
            """);
        using var manager = CreateManager(factory);

        using var response = await SendAsync(manager, HttpMethod.Get, ProjectsUrl());

        var waiting = (await JsonOfAsync(response)).GetProperty("quotationsWithoutProject");
        Assert.Equal([newest.Id, setup.Quotation.Id], waiting.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task AReaderGetsNullQuotationsWithoutProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, ProjectsUrl(), evidenceFile: "projects_list_reader.json");

        var body = await JsonOfAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("quotationsWithoutProject").ValueKind);
        Assert.Empty(body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task TheListFiltersByStatusAndSearchesByProjectOrCustomerName()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        await CreateProjectAsync(manager, setup);

        async Task<int> CountAsync(string query)
        {
            using var response = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}?{query}");
            return (await JsonOfAsync(response)).GetProperty("items").GetArrayLength();
        }

        Assert.Equal(0, await CountAsync("status=Paused"));
        Assert.Equal(1, await CountAsync("status=Active"));
        Assert.Equal(1, await CountAsync("status=active"));
        Assert.Equal(1, await CountAsync("q=esencial"));
        Assert.Equal(1, await CountAsync("q=pacientes"));
        Assert.Equal(0, await CountAsync("q=zzz"));
        // Sin comodines: el «%» se busca como el carácter, no como «cualquier cosa».
        Assert.Equal(0, await CountAsync("q=%25"));
        using var invalid = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}?status=Archived");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var (code, errors) = await ProblemOfAsync(invalid);
        Assert.Equal("validation.failed", code);
        Assert.Contains("status", errors.Keys);
    }

    // Tarjeta 804: sin status sólo los vivos, y Finished junta los dos terminados. Los estados van por SQL: acá se prueba la consulta.
    [Fact]
    public async Task TheListBringsTheLiveOnesAndFiltersTheFinishedOnes()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var active = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var paused = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var closed = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var cancelled = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        await ExecuteSqlAsync(factory, $"UPDATE projects.projects SET status = 'Paused' WHERE id = '{paused}'");
        await ExecuteSqlAsync(
            factory,
            $"UPDATE projects.projects SET status = 'Closed', closed_on = '2026-01-15', closing_note = 'Entregado' WHERE id = '{closed}'");
        await ExecuteSqlAsync(
            factory,
            $"""
            UPDATE projects.projects SET status = 'Cancelled', cancelled_at = '2026-01-16T15:00:00Z', cancel_reason = 'El cliente no sigue'
            WHERE id = '{cancelled}'
            """);
        using var reader = CreateReader(factory);

        async Task<List<JsonElement>> ItemsAsync(string query)
        {
            using var response = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}{query}");
            return [.. (await JsonOfAsync(response)).GetProperty("items").EnumerateArray()];
        }

        async Task AssertListsAsync(string query, params Guid[] expected) =>
            Assert.Equal(expected.Order(), (await ItemsAsync(query)).Select(item => item.GetProperty("id").GetGuid()).Order());

        await AssertListsAsync(string.Empty, active, paused);
        await AssertListsAsync("?status=Active", active);
        await AssertListsAsync("?status=Paused", paused);
        await AssertListsAsync("?status=Closed", closed);
        await AssertListsAsync("?status=Cancelled", cancelled);
        await AssertListsAsync("?status=Finished", closed, cancelled);
        await AssertListsAsync("?status=finished", closed, cancelled);

        var closedRow = Assert.Single(await ItemsAsync("?status=Closed"));
        Assert.Equal("2026-01-15", closedRow.GetProperty("closedOn").GetString());
        Assert.Equal("Entregado", closedRow.GetProperty("closingNote").GetString());
        Assert.Equal(JsonValueKind.Null, closedRow.GetProperty("cancelledAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, closedRow.GetProperty("cancelReason").ValueKind);
        var cancelledRow = Assert.Single(await ItemsAsync("?status=Cancelled"));
        Assert.Equal(
            new DateTimeOffset(2026, 1, 16, 15, 0, 0, TimeSpan.Zero), cancelledRow.GetProperty("cancelledAt").GetDateTimeOffset());
        Assert.Equal("El cliente no sigue", cancelledRow.GetProperty("cancelReason").GetString());
        Assert.Equal(JsonValueKind.Null, cancelledRow.GetProperty("closedOn").ValueKind);
    }

    // Tarjeta 806: la lista lleva el plazo de soporte cotizado. 2026-01-15 más 90 días es 2026-04-15, ya vencido.
    [Fact]
    public async Task TheListCarriesTheSupportTerm()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(
            factory, Modules.Quotations.Domain.ProjectBillingMode.Fixed, supportDays: 90);
        using var manager = CreateManager(factory);
        var quoted = (await CreateProjectAsync(manager, setup)).GetProperty("id").GetGuid();
        var blank = await InsertBlankProjectAsync(factory, setup.Members.Worker.MembershipId);

        async Task<Dictionary<Guid, JsonElement>> SupportsAsync(string query)
        {
            using var response = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}{query}");
            return (await JsonOfAsync(response)).GetProperty("items").EnumerateArray()
                .ToDictionary(item => item.GetProperty("id").GetGuid(), item => item.GetProperty("support"));
        }

        var live = await SupportsAsync(string.Empty);
        Assert.Equal(90, live[quoted].GetProperty("days").GetInt32());
        Assert.Equal(JsonValueKind.Null, live[quoted].GetProperty("endsOn").ValueKind);
        Assert.Equal("NotStarted", live[quoted].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, live[blank].ValueKind);

        await ExecuteSqlAsync(
            factory, $"UPDATE projects.projects SET status = 'Closed', closed_on = '2026-01-15' WHERE id = '{quoted}'");

        var closed = (await SupportsAsync("?status=Closed"))[quoted];
        Assert.Equal("2026-04-15", closed.GetProperty("endsOn").GetString());
        Assert.Equal("Ended", closed.GetProperty("status").GetString());
    }

    [Fact]
    public async Task ASearchLongerThan200CharactersIs422WithTheSearchField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        using var tooLong = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}?q={new string('a', 201)}");
        using var atTheLimit = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}?q={new string('a', 200)}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        var (code, errors) = await ProblemOfAsync(tooLong);
        Assert.Equal("validation.failed", code);
        Assert.Contains("search", errors.Keys);
        Assert.Equal(HttpStatusCode.OK, atTheLimit.StatusCode);
    }

    [Fact]
    public async Task TheListNeedsProjectsRead()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateClient(factory, SubjectId, TenantId);

        using var response = await SendAsync(client, HttpMethod.Get, ProjectsUrl());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task TheBoardReadsTheEpicsAndStories()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var created = await CreateProjectAsync(manager, setup);
        var id = created.GetProperty("id").GetGuid();

        // Lo lee quien lo creó: sus acciones permitidas (gestionar) son las mismas en las dos respuestas.
        using var response = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}", evidenceFile: "projects_board.json");

        var board = await JsonOfAsync(response);
        // Lo que devuelve crear es lo mismo que lo que lee el tablero.
        Assert.Equal(created.GetRawText(), board.GetRawText());
        Assert.Equal("Portal de pacientes", board.GetProperty("name").GetString());
        Assert.Equal("Walter Trabajador", board.GetProperty("responsibleName").GetString());
        var epics = board.GetProperty("epics").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil"], epics.Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal([DiscoveryPhase, MobilePhase], epics.Select(epic => epic.GetProperty("sourcePhaseId").GetGuid()));
        var stories = board.GetProperty("stories").EnumerateArray().ToList();
        Assert.Equal(["HU-1", "HU-2", "HU-3", "HU-4"], stories.Select(story => story.GetProperty("key").GetString()));
        Assert.All(stories, story =>
        {
            Assert.Equal("ToDo", story.GetProperty("column").GetString());
            Assert.Equal(JsonValueKind.Null, story.GetProperty("assigneeMemberId").ValueKind);
            Assert.Equal(JsonValueKind.Null, story.GetProperty("assigneeName").ValueKind);
        });
    }

    [Fact]
    public async Task TheBoardOffersMoveAndEditOnlyWithProjectsWork()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var id = (await CreateProjectAsync(manager, setup)).GetProperty("id").GetGuid();
        using var worker = CreateWorkerClient(factory, setup.Members.Worker);
        using var reader = CreateReader(factory);

        using var asWorker = await SendAsync(worker, HttpMethod.Get, $"{ProjectsUrl()}/{id}", evidenceFile: "projects_board_worker.json");
        using var asReader = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/{id}");
        using var asManager = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}");

        Assert.Equal(
            ["MoveStory", "EditStory", "LogTime"],
            (await JsonOfAsync(asWorker)).GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        Assert.Empty((await JsonOfAsync(asReader)).GetProperty("allowedActions").EnumerateArray());
        // Gestionar no concede trabajar el tablero: sin projects.work el gerente no ve mover ni editar, sólo las de gestionar.
        Assert.Equal(
            ["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"],
            (await JsonOfAsync(asManager)).GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
    }

    [Fact]
    public async Task TheBoardOffersCreateAndEpicActionsOnlyWithProjectsManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var id = (await CreateProjectAsync(manager, setup)).GetProperty("id").GetGuid();
        using var everything = CreateClient(
            factory, SubjectId, TenantId,
            Modules.Projects.Application.ProjectsPermissions.Read,
            Modules.Projects.Application.ProjectsPermissions.Work,
            Modules.Projects.Application.ProjectsPermissions.Manage);
        using var reader = CreateReader(factory);

        using var asManager = await SendAsync(
            manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}", evidenceFile: "projects_board_manager_actions.json");
        using var asEverything = await SendAsync(everything, HttpMethod.Get, $"{ProjectsUrl()}/{id}");
        using var asReader = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/{id}");

        static string[] ActionsOf(JsonElement board) =>
            board.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!).ToArray();
        Assert.Equal(["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"], ActionsOf(await JsonOfAsync(asManager)));
        Assert.Equal(
            ["MoveStory", "EditStory", "LogTime", "CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"], ActionsOf(await JsonOfAsync(asEverything)));
        Assert.Empty(ActionsOf(await JsonOfAsync(asReader)));
    }

    [Fact]
    public async Task TheBoardCountsTheStoriesDone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var id = (await CreateProjectAsync(manager, setup)).GetProperty("id").GetGuid();
        // Ninguna ruta mueve todavía una historia de columna: HU-1 y HU-3 pasan a Hecha por SQL, como los demás estados inalcanzables.
        await ExecuteSqlAsync(
            factory,
            $"UPDATE projects.project_stories SET \"column\" = 'Done' WHERE project_id = '{id}' AND number IN (1, 3)");
        using var reader = CreateReader(factory);

        using var response = await SendAsync(
            reader, HttpMethod.Get, $"{ProjectsUrl()}/{id}", evidenceFile: "projects_board_stories_done.json");

        var board = await JsonOfAsync(response);
        Assert.Equal(2, board.GetProperty("storiesDone").GetInt32());
        Assert.Equal(4, board.GetProperty("storiesTotal").GetInt32());
    }

    [Fact]
    public async Task AProjectOfAnotherTenantIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var id = (await CreateProjectAsync(manager, setup)).GetProperty("id").GetGuid();
        await SeedTenantAsync(factory, OtherTenantId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, Modules.Projects.Application.ProjectsPermissions.Read);

        // En su propia empresa, el proyecto no existe: 404. En la ruta de otra empresa, 403 (un 404 confirmaría que el id existe).
        using var notFound = await SendAsync(
            other, HttpMethod.Get, $"{ProjectsUrl(OtherTenantId)}/{id}", evidenceFile: "projects_project_other_tenant_not_found.json");
        using var denied = await SendAsync(other, HttpMethod.Get, $"{ProjectsUrl()}/{id}");
        using var invented = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{Guid.CreateVersion7()}");

        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(notFound)).Code);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(denied)).Code);
        Assert.Equal(HttpStatusCode.NotFound, invented.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(invented)).Code);
    }

    private static string[] AllPropertyNames(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => [.. element.EnumerateObject().SelectMany(property => AllPropertyNames(property.Value).Prepend(property.Name))],
        JsonValueKind.Array => [.. element.EnumerateArray().SelectMany(AllPropertyNames)],
        _ => [],
    };

    [Fact]
    public async Task TheQuotedScopeIsTheApprovedOneWithoutPrices()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        var developmentType = await SeedRoleAndServiceTypeAsync(factory);
        await SetPlanAsync(factory, setup.Quotation.Id, SeedPlan(setup.Members.Advisor.MembershipId, developmentServiceType: developmentType));
        using var manager = CreateManager(factory);
        var id = (await CreateProjectAsync(manager, setup)).GetProperty("id").GetGuid();
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/{id}/quoted-scope", evidenceFile: "projects_quoted_scope.json");

        var scope = await JsonOfAsync(response);
        Assert.Equal(setup.Quotation.Id, scope.GetProperty("quotationId").GetGuid());
        Assert.Equal(setup.Quotation.Number, scope.GetProperty("quotationNumber").GetString());
        var phases = scope.GetProperty("phases").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], phases.Select(phase => phase.GetProperty("name").GetString()));
        Assert.Equal([false, true, true], phases.Select(phase => phase.GetProperty("optional").GetBoolean()));
        Assert.Equal([true, true, false], phases.Select(phase => phase.GetProperty("accepted").GetBoolean()));
        Assert.Equal(
            ["Talleres con el cliente", "Mapa de procesos"],
            phases[0].GetProperty("items").EnumerateArray().Select(item => item.GetProperty("text").GetString()));
        var workshop = phases[0].GetProperty("items")[0];
        Assert.Equal(WorkshopsItem, workshop.GetProperty("itemId").GetGuid());
        Assert.Equal(developmentType, workshop.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Desarrollo", workshop.GetProperty("serviceTypeName").GetString());
        var estimate = Assert.Single(workshop.GetProperty("estimates").EnumerateArray());
        Assert.Equal(DevelopmentRole, estimate.GetProperty("roleId").GetGuid());
        Assert.Equal("Desarrollo", estimate.GetProperty("roleName").GetString());
        Assert.Equal(8m, estimate.GetProperty("hours").GetDecimal());
        // El tipo de servicio de la app móvil ya no existe: el id viaja y el nombre es null.
        var app = phases[1].GetProperty("items")[0];
        Assert.Equal(MobileServiceType, app.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal(JsonValueKind.Null, app.GetProperty("serviceTypeName").ValueKind);
        var loose = Assert.Single(scope.GetProperty("items").EnumerateArray());
        Assert.Equal("Capacitación", loose.GetProperty("text").GetString());
        Assert.Equal("El cliente aporta el contenido.", scope.GetProperty("assumptions").GetString());
        Assert.Equal("No incluye hosting.", scope.GetProperty("exclusions").GetString());
    }

    [Fact]
    public async Task NoResponseCarriesPricesRatesOrAmounts()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        await SeedRoleAndServiceTypeAsync(factory);
        using var manager = CreateManager(factory);
        string[] forbidden = ["price", "rate", "value", "amount", "tax", "milestone", "suggested", "currency"];
        string[] trapNumbers = ["1234567", "7654321", "120000"];

        using var preview = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/quotations/{setup.Quotation.Id}/project-preview");
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var id = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var list = await SendAsync(manager, HttpMethod.Get, ProjectsUrl());
        using var board = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}");
        using var scope = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}/quoted-scope");

        foreach (var response in new[] { preview, created, list, board, scope })
        {
            var text = await BodyAsync(response);
            Assert.True(response.IsSuccessStatusCode, text);
            foreach (var number in trapNumbers)
            {
                Assert.DoesNotContain(number, text, StringComparison.Ordinal);
            }

            // closingMilestones (tarjeta 804) y deliveryMilestones (tarjeta 859) son nombres de hitos para los diálogos de cerrar y de registrar
            // la entrega, sin montos: son las dos únicas excepciones a «milestone».
            foreach (var name in AllPropertyNames(JsonDocument.Parse(text).RootElement)
                         .Where(name => name is not ("closingMilestones" or "deliveryMilestones")))
            {
                foreach (var word in forbidden)
                {
                    Assert.DoesNotContain(word, name, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    [Fact]
    public async Task EditingTheQuotationLaterDoesNotChangeTheQuotedScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var id = (await CreateProjectAsync(manager, setup)).GetProperty("id").GetGuid();
        using var beforeScope = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}/quoted-scope");
        using var beforeBoard = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}");
        var scopeBefore = await BodyAsync(beforeScope);
        var boardBefore = await BodyAsync(beforeBoard);
        // Sin esto la prueba compararía dos respuestas vacías de una ruta que no existe.
        Assert.Equal(HttpStatusCode.OK, beforeScope.StatusCode);
        Assert.Equal(HttpStatusCode.OK, beforeBoard.StatusCode);

        // Ninguna ruta edita una cotización aprobada: el plan se reescribe por SQL, como las pruebas de Quotations ponen estados que
        // ninguna ruta alcanza. Una fase renombrada y un ítem nuevo.
        var edited = SeedPlan(setup.Members.Advisor.MembershipId);
        var phases = edited.Scope.Phases.ToList();
        phases[0] = phases[0] with
        {
            Name = "Descubrimiento v2",
            Items = [.. phases[0].Items, new Modules.Quotations.Domain.ProjectPlanItem(Guid.CreateVersion7(), "Taller extra", null, [])],
        };
        await SetPlanAsync(factory, setup.Quotation.Id, edited with { Scope = edited.Scope with { Phases = phases } });

        using var afterScope = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}/quoted-scope");
        using var afterBoard = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{id}");

        Assert.Equal(scopeBefore, await BodyAsync(afterScope));
        Assert.Equal(boardBefore, await BodyAsync(afterBoard));
        Assert.DoesNotContain("Descubrimiento v2", scopeBefore, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProjectWithoutQuotationHasNoQuotedScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var id = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        using var reader = CreateReader(factory);

        using var scope = await SendAsync(
            reader, HttpMethod.Get, $"{ProjectsUrl()}/{id}/quoted-scope", evidenceFile: "projects_quoted_scope_without_quotation.json");
        using var board = await SendAsync(
            reader, HttpMethod.Get, $"{ProjectsUrl()}/{id}", evidenceFile: "projects_board_without_stories.json");

        Assert.Equal(HttpStatusCode.NotFound, scope.StatusCode);
        Assert.Equal("projects.project.no_quoted_scope", (await ProblemOfAsync(scope)).Code);
        var body = await JsonOfAsync(board);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("quotationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("quotationNumber").ValueKind);
        Assert.Empty(body.GetProperty("epics").EnumerateArray());
        // Los dos conteos viajan aunque no haya historias.
        Assert.Equal(0, body.GetProperty("storiesDone").GetInt32());
        Assert.Equal(0, body.GetProperty("storiesTotal").GetInt32());
    }
}
