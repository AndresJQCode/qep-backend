using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using ProjectBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// El consumo de horas por HTTP (tarjeta 790). Los esperados son literales del seed de <see cref="ProjectsQuotationSeed"/> (8 h por ítem:
/// «Descubrimiento» 960, «App móvil» 480, «Capacitación» suelta 480 y, al agregarla, «Integraciones» 480) y del reloj fijo, no lo que calcula el
/// código.
/// </summary>
public sealed class ProjectHoursApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenWithClockAsync()
    {
        var clock = new MutableTenantClock(Now);
        return await OpenAsync(configureServices: clock.Replace());
    }

    private static object Body(int minutes) => new { date = "2026-12-19", minutes, note = (string?)null };

    private static async Task LogAsync(HttpClient client, Guid projectId, Guid storyId, int minutes)
    {
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories/{storyId}/time-entries", Body(minutes));
        await JsonOfAsync(response, HttpStatusCode.Created);
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string url)
    {
        using var response = await SendAsync(client, HttpMethod.Get, url);
        return await JsonOfAsync(response);
    }

    private static Guid StoryOf(JsonElement board, string title) =>
        board.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("title").GetString() == title)
            .GetProperty("id").GetGuid();

    private static JsonElement EpicOf(JsonElement board, string name) =>
        board.GetProperty("epics").EnumerateArray().Single(epic => epic.GetProperty("name").GetString() == name);

    private static (int Logged, int? Estimated, string? Status) HoursOf(JsonElement element)
    {
        var estimated = element.GetProperty("estimatedMinutes");
        return (
            element.GetProperty("loggedMinutes").GetInt32(),
            estimated.ValueKind == JsonValueKind.Null ? null : estimated.GetInt32(),
            element.GetProperty("hoursStatus").GetString());
    }

    private static async Task<IReadOnlyList<(string? Status, int Logged, int Estimated, int Notice)>> NoticesAsync(QepApiFactory factory) =>
        (await ProjectsWorkerTestSupport.OutboxPayloadsAsync(factory, ProjectsEventNames.HoursThresholdReached))
            .Select(payload => (
                payload.GetProperty("status").GetString(),
                payload.GetProperty("loggedMinutes").GetInt32(),
                payload.GetProperty("estimatedMinutes").GetInt32(),
                payload.GetProperty("notice").GetInt32()))
            .ToList();

    private static List<Guid> IdsOf(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    [Fact]
    public async Task TheHoursMoveWithEveryWriteAndNotifyEachCrossing()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var reader = CreateReader(factory);

        await LogAsync(walter, opened.ProjectId, opened.Stories["HU-1"], 1439);
        Assert.Equal((1439, 1920, "OnTrack"), HoursOf(await opened.GetBoardAsync(reader)));
        Assert.Empty(await NoticesAsync(factory));

        await LogAsync(walter, opened.ProjectId, opened.Stories["HU-2"], 1);
        Assert.Equal((1440, 1920, "AtRisk"), HoursOf(await opened.GetBoardAsync(reader)));
        Assert.Equal([("AtRisk", 1440, 1920, 1)], await NoticesAsync(factory));

        // Una historia agregada queda fuera del alcance: sus horas no cuentan.
        using var added = await SendAsync(
            lina, HttpMethod.Post, opened.StoriesUrl,
            new { title = "Integración con la pasarela de pagos", serviceTypeId = opened.DevelopmentType }, ifMatch: "\"1\"");
        var extra = (await JsonOfAsync(added, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await LogAsync(walter, opened.ProjectId, extra, 600);
        Assert.Equal((1440, 1920, "AtRisk"), HoursOf(await opened.GetBoardAsync(reader)));
        Assert.Single(await NoticesAsync(factory));

        await LogAsync(walter, opened.ProjectId, opened.Stories["HU-3"], 481);
        Assert.Equal((1921, 1920, "Over"), HoursOf(await opened.GetBoardAsync(reader)));
        Assert.Equal([("AtRisk", 1440, 1920, 1), ("Over", 1921, 1920, 2)], await NoticesAsync(factory));

        // La fase sube el estimado y el consumo baja de nivel sin avisar.
        using var phase = await SendAsync(
            lina, HttpMethod.Post, $"{opened.BoardUrl}/optional-phases/{IntegrationsPhase}", ifMatch: "\"2\"");
        var board = await JsonOfAsync(phase, HttpStatusCode.Created);
        Assert.Equal((1921, 2400, "AtRisk"), HoursOf(board));
        Assert.Equal(2, (await NoticesAsync(factory)).Count);

        await LogAsync(walter, opened.ProjectId, StoryOf(board, "Conector con el ERP"), 480);
        Assert.Equal((2401, 2400, "Over"), HoursOf(await opened.GetBoardAsync(reader)));
        Assert.Equal(
            [("AtRisk", 1440, 1920, 1), ("Over", 1921, 1920, 2), ("Over", 2401, 2400, 3)], await NoticesAsync(factory));

        var listed = Assert.Single((await GetAsync(reader, ProjectsUrl())).GetProperty("items").EnumerateArray());
        Assert.Equal((2401, 2400, "Over"), HoursOf(listed));
        Assert.Equal([opened.ProjectId], IdsOf(await GetAsync(reader, $"{ProjectsUrl()}?hoursStatus=over")));
        Assert.Empty(IdsOf(await GetAsync(reader, $"{ProjectsUrl()}?hoursStatus=OnTrack")));
        using var unknown = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}?hoursStatus=Late");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        var (code, errors) = await ProblemOfAsync(unknown);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["hoursStatus"], errors.Keys);
    }

    [Fact]
    public async Task TwoSimultaneousEntriesLeaveOneNotice()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        await LogAsync(walter, opened.ProjectId, opened.Stories["HU-1"], 1400);
        Assert.Empty(await NoticesAsync(factory));

        var responses = await Task.WhenAll(
            LogTimeAsync(walter, opened, "HU-2", Body(100)), LogTimeAsync(walter, opened, "HU-3", Body(100)));
        using var one = responses[0];
        using var two = responses[1];

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.Created, HttpStatusCode.Created], responses);
        // Quien toma primero el candado sólo ve lo suyo (la otra no ha confirmado): 1500. La segunda ya encuentra el nivel avisado.
        Assert.Equal([("AtRisk", 1500, 1920, 1)], await NoticesAsync(factory));
    }

    [Fact]
    public async Task TheHoursMatchProfitability()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var serviceType = await SeedServiceTypeAsync(factory, "Consultoría", "Consultoría a la medida", "SRV-CON");
        await PutRolesWithDollarRatesAsync(factory);
        var projectId = await ProjectBillingApiTests.CreateProjectAsync(factory, setup);
        using var walter = CreateWorkerClient(factory, setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, setup.Members.Lead);
        using var reader = CreateReader(factory);
        using var added = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories",
            new { title = "Exportar a Excel", serviceTypeId = serviceType }, ifMatch: "\"1\"");
        var extra = (await JsonOfAsync(added, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var opened = await GetAsync(reader, $"{ProjectsUrl()}/{projectId}");
        await LogAsync(walter, projectId, StoryOf(opened, "Talleres con el cliente"), 60);
        await LogAsync(walter, projectId, StoryOf(opened, "Mapa de procesos"), 30);
        await LogAsync(walter, projectId, StoryOf(opened, "App iOS y Android"), 15);
        await LogAsync(walter, projectId, extra, 60);

        var board = await GetAsync(reader, $"{ProjectsUrl()}/{projectId}");
        using var biller = CreateBillingClient(factory);
        var profitability = await GetAsync(biller, $"{ProjectsUrl()}/{projectId}/profitability");

        Assert.Equal((105, 1920, "OnTrack"), HoursOf(board));
        Assert.Equal((90, 960, "OnTrack"), HoursOf(EpicOf(board, "Descubrimiento")));
        Assert.Equal((15, 480, "OnTrack"), HoursOf(EpicOf(board, "App móvil")));
        // Rentabilidad mide costo e incluye lo fuera del alcance: 105 + 60.
        Assert.Equal(165, profitability.GetProperty("minutes").GetInt32());
        Assert.Equal(60, profitability.GetProperty("outOfScope").GetProperty("minutes").GetInt32());
        var discovery = profitability.GetProperty("byPhase").EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == "Descubrimiento");
        Assert.Equal(90, discovery.GetProperty("minutes").GetInt32());
        Assert.Equal(960, discovery.GetProperty("estimatedMinutes").GetInt32());
        var mobile = profitability.GetProperty("byPhase").EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == "App móvil");
        Assert.Equal(15, mobile.GetProperty("minutes").GetInt32());
        Assert.Equal(480, mobile.GetProperty("estimatedMinutes").GetInt32());
    }

    // Tarjeta 812: tres formas de un alcance roto (no se puede leer, sin las listas, horas que no caben en minutos). La lista responde y muestra
    // esos proyectos sin estimado; el tablero del roto sigue fallando.
    [Fact]
    public async Task AnUnreadableScopeDoesNotBreakTheListButItsOwnBoardFails()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var healthy = await OpenedBoard.OpenAsync(factory);
        var unreadable = await OpenAnotherAsync(factory, healthy.Setup);
        var withoutLists = await OpenAnotherAsync(factory, healthy.Setup);
        var tooManyHours = await OpenAnotherAsync(factory, healthy.Setup);
        using var walter = CreateWorkerClient(factory, healthy.Setup.Members.Worker);
        using var reader = CreateReader(factory);
        await LogAsync(walter, healthy.ProjectId, healthy.Stories["HU-1"], 1440);
        foreach (var (projectId, storyId) in new[] { unreadable, withoutLists, tooManyHours })
        {
            await LogAsync(walter, projectId, storyId, 30);
        }

        await ExecuteSqlAsync(
            factory,
            $$$"""UPDATE projects.projects SET quoted_scope = '{{"phases": "x"}}' WHERE id = '{{{unreadable.ProjectId}}}'""");
        await ExecuteSqlAsync(
            factory,
            $$$"""UPDATE projects.projects SET quoted_scope = '{{}}' WHERE id = '{{{withoutLists.ProjectId}}}'""");
        await ExecuteSqlAsync(
            factory,
            $$$"""
            UPDATE projects.projects SET quoted_scope = jsonb_set(quoted_scope, '{{items,0,estimates,0,hours}}', '40000000')
            WHERE id = '{{{tooManyHours.ProjectId}}}'
            """);

        var items = (await GetAsync(reader, ProjectsUrl())).GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetGuid());
        var atRisk = await GetAsync(reader, $"{ProjectsUrl()}?hoursStatus=AtRisk");
        using var board = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/{unreadable.ProjectId}");

        Assert.Equal(4, items.Count);
        Assert.Equal((1440, 1920, "AtRisk"), HoursOf(items[healthy.ProjectId]));
        Assert.Equal((30, null, null), HoursOf(items[unreadable.ProjectId]));
        Assert.Equal((30, null, null), HoursOf(items[withoutLists.ProjectId]));
        Assert.Equal((30, null, null), HoursOf(items[tooManyHours.ProjectId]));
        Assert.Equal([healthy.ProjectId], IdsOf(atRisk));
        Assert.Equal(HttpStatusCode.InternalServerError, board.StatusCode);
    }

    // Tarjeta 812: un alcance sin estimado calculable no rechaza el tiempo. Se guarda, sin aviso, por las vías que mueven minutos: registrar,
    // editar y borrar a mano, arrancar (que detiene el anterior) y detener el cronómetro.
    [Theory]
    [InlineData("'{{}}'")]
    [InlineData("jsonb_set(quoted_scope, '{{items,0,estimates,0,hours}}', '40000000')")]
    public async Task TimeOnAScopeWithoutAComputableEstimateIsSavedWithoutNotice(string brokenScope)
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var reader = CreateReader(factory);
        await BreakScopeAsync(factory, opened.ProjectId, brokenScope);

        using var logged = await LogTimeAsync(walter, opened, "HU-1", Body(1440));
        var entriesUrl = $"{opened.StoryUrl("HU-1")}/time-entries";
        var entry = Assert.Single((await JsonOfAsync(logged, HttpStatusCode.Created)).GetProperty("items").EnumerateArray())
            .GetProperty("id").GetGuid();
        using var edited = await SendAsync(walter, HttpMethod.Put, $"{entriesUrl}/{entry}", Body(600));
        using var other = await LogTimeAsync(walter, opened, "HU-1", Body(30));
        var extra = (await JsonOfAsync(other, HttpStatusCode.Created)).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).Single(id => id != entry);
        using var deleted = await SendAsync(walter, HttpMethod.Delete, $"{entriesUrl}/{extra}");
        using var first = await SendAsync(walter, HttpMethod.Post, StartTimerUrl(opened, "HU-2"));
        using var second = await SendAsync(walter, HttpMethod.Post, StartTimerUrl(opened, "HU-3"));
        using var stopped = await SendAsync(walter, HttpMethod.Post, StopTimerUrl);
        using var board = await SendAsync(reader, HttpMethod.Get, opened.BoardUrl);

        Assert.Equal(600, (await JsonOfAsync(edited)).GetProperty("totalMinutes").GetInt32());
        Assert.Equal(600, (await JsonOfAsync(deleted)).GetProperty("totalMinutes").GetInt32());
        var kept = Assert.Single((await GetAsync(reader, entriesUrl)).GetProperty("items").EnumerateArray());
        Assert.Equal((entry, 600), (kept.GetProperty("id").GetGuid(), kept.GetProperty("minutes").GetInt32()));
        await JsonOfAsync(first);
        await JsonOfAsync(second);
        Assert.Equal(1, (await JsonOfAsync(stopped)).GetProperty("minutes").GetInt32());
        var listed = Assert.Single((await GetAsync(reader, ProjectsUrl())).GetProperty("items").EnumerateArray());
        Assert.Equal((602, null, null), HoursOf(listed));
        Assert.Empty(await NoticesAsync(factory));
        Assert.Equal(HttpStatusCode.InternalServerError, board.StatusCode);
    }

    // Con el jsonb ilegible, lo que carga el proyecto entero (registrar a mano, arrancar en él) sigue fallando como el tablero; detener el
    // cronómetro no lo carga y guarda el tiempo, también cuando lo detiene arrancar en otro proyecto.
    [Fact]
    public async Task AnUnreadableScopeDoesNotStopTheTimerFromSavingItsTime()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var healthy = await OpenedBoard.OpenAsync(factory);
        var broken = await OpenAnotherAsync(factory, healthy.Setup);
        using var walter = CreateWorkerClient(factory, healthy.Setup.Members.Worker);
        using var reader = CreateReader(factory);
        var brokenStory = $"{ProjectsUrl()}/{broken.ProjectId}/stories/{broken.StoryId}";
        using var running = await SendAsync(walter, HttpMethod.Post, $"{brokenStory}/timer/start");
        await JsonOfAsync(running);
        await BreakScopeAsync(factory, broken.ProjectId, """'{{"phases": "x"}}'""");

        using var stopped = await SendAsync(walter, HttpMethod.Post, StopTimerUrl);
        using var logged = await SendAsync(walter, HttpMethod.Post, $"{brokenStory}/time-entries", Body(30));
        using var started = await SendAsync(walter, HttpMethod.Post, $"{brokenStory}/timer/start");

        Assert.Equal(1, (await JsonOfAsync(stopped)).GetProperty("minutes").GetInt32());
        Assert.Equal(HttpStatusCode.InternalServerError, logged.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, started.StatusCode);

        // El cronómetro que corre en el roto lo detiene arrancar en el sano: el sano se carga, el roto no.
        await BreakScopeAsync(factory, broken.ProjectId, "NULL");
        using var again = await SendAsync(walter, HttpMethod.Post, $"{brokenStory}/timer/start");
        await JsonOfAsync(again);
        await BreakScopeAsync(factory, broken.ProjectId, """'{{"phases": "x"}}'""");
        using var switched = await SendAsync(walter, HttpMethod.Post, StartTimerUrl(healthy, "HU-1"));
        await JsonOfAsync(switched);
        var items = (await GetAsync(reader, ProjectsUrl())).GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetGuid());
        Assert.Equal((2, null, null), HoursOf(items[broken.ProjectId]));
        Assert.Empty(await NoticesAsync(factory));
    }

    private static Task<int> BreakScopeAsync(QepApiFactory factory, Guid projectId, string scopeSql) =>
        ExecuteSqlAsync(factory, $"UPDATE projects.projects SET quoted_scope = {scopeSql} WHERE id = '{projectId}'");

    /// <summary>Otro proyecto del mismo cliente, desde otra cotización aprobada del seed, con la historia HU-1 para registrarle tiempo.</summary>
    private static async Task<(Guid ProjectId, Guid StoryId)> OpenAnotherAsync(QepApiFactory factory, Setup setup)
    {
        var quotation = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveAsync(factory, quotation.Id);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        var story = board.GetProperty("stories").EnumerateArray().Single(row => row.GetProperty("key").GetString() == "HU-1");
        return (board.GetProperty("id").GetGuid(), story.GetProperty("id").GetGuid());
    }
}
