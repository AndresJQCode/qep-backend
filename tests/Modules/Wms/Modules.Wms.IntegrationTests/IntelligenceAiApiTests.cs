using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.RelocationTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §10.2: las rutas de IA por HTTP, con un doble del modelo.</summary>
public sealed class IntelligenceAiApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string StatusUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/intelligence/ai-status";

    private static string RecommendationUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{ProposalsUrl(warehouseId, tenantId)}/recommendation";

    private static string ExplanationUrl(Guid warehouseId, Guid id, string tenantId = TenantId) =>
        $"{ProposalUrl(warehouseId, id, tenantId)}/explanation";

    private static string QuestionsUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/intelligence/questions";

    private static string LogUrl(Guid warehouseId, string? cursor = null, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/intelligence/ai-log{(cursor is null ? string.Empty : $"?cursor={cursor}")}";

    private static Task<HttpResponseMessage> RecommendAsync(HttpClient client, Guid warehouseId) =>
        client.SendAsync(Post(RecommendationUrl(warehouseId)), Ct);

    private static Task<HttpResponseMessage> ExplainAsync(HttpClient client, Guid warehouseId, Guid id) =>
        client.SendAsync(Post(ExplanationUrl(warehouseId, id)), Ct);

    private static Task<HttpResponseMessage> AskAsync(
        HttpClient client, Guid warehouseId, string? question = "¿Dónde pierdo más tiempo?") =>
        client.SendAsync(Post(QuestionsUrl(warehouseId), new { question }), Ct);

    private static Task<long> RowsAsync(TestDatabase database, string table) =>
        ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table}");

    private sealed record World(
        TestDatabase Database, QepApiFactory Factory, Site Site, HttpClient Client, FakeWarehouseAiAnalyst Ai)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await DisposeHostAsync(Factory, Database);
        }
    }

    // Host propio: cambia servicios del contenedor.
    private static async Task<World> ArrangeAsync(Action<IServiceCollection>? configure = null)
    {
        var ai = new FakeWarehouseAiAnalyst();
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            ai.Register(services);
            configure?.Invoke(services);
        });
        return await DisposeOnFailureAsync(() => DisposeHostAsync(factory, database), async () =>
        {
            var site = await ArrangeSiteAsync(database, factory);
            await ActivateProfileAsync(factory, site);
            return new World(database, factory, site, CreatePlanner(factory), ai);
        });
    }

    // Criterio 1.
    [Fact]
    public async Task ARecommendationCreatesNoProposalNorTask()
    {
        await using var world = await ArrangeAsync();
        var inventory = await InventoryOfAsync(world.Database);

        var recommendation = await JsonAsync(await RecommendAsync(world.Client, world.Site.Warehouse), HttpStatusCode.OK);

        Assert.Equal(0, await RowsAsync(world.Database, "relocation_proposals"));
        Assert.Equal(0, await RowsAsync(world.Database, "tasks"));
        Assert.Equal(inventory, await InventoryOfAsync(world.Database));
        Assert.Equal("LessTravel", recommendation.GetProperty("params").GetProperty("objective").GetString());
        Assert.Equal("All", recommendation.GetProperty("params").GetProperty("scope").GetString());
        Assert.Equal(7, recommendation.GetProperty("params").GetProperty("maxMoves").GetInt32());
        Assert.True(recommendation.GetProperty("rules").GetProperty("comfortLevelsOnly").GetBoolean());
        Assert.False(recommendation.GetProperty("rules").GetProperty("sameAisleOnly").GetBoolean());
        Assert.Equal(2, recommendation.GetProperty("explanation").GetArrayLength());
        // El id inventado (f99) se descarta; el valor del citado sale del servidor.
        var evidence = Assert.Single(recommendation.GetProperty("evidence").EnumerateArray().ToList());
        Assert.Equal("WindowDays", evidence.GetProperty("fact").GetString());
        Assert.Equal(10m, evidence.GetProperty("value").GetDecimal());
        Assert.Equal(
            ["Layout", "OperatingProfile", "PickHistory", "Stock"],
            recommendation.GetProperty("sources").EnumerateArray().Select(source => source.GetProperty("kind").GetString()));
        Assert.NotEqual(Guid.Empty, recommendation.GetProperty("aiRequestId").GetGuid());
    }

    // Criterio 2.
    [Fact]
    public async Task AnUnknownEnumFromTheAiIs502InvalidAnswerAndLogged()
    {
        await using var world = await ArrangeAsync();
        world.Ai.Result = FakeWarehouseAiAnalyst.Ok(
            FakeWarehouseAiAnalyst.Recommended.Replace("LessTravel", "Faster", StringComparison.Ordinal));

        var response = await RecommendAsync(world.Client, world.Site.Warehouse);
        var problem = await JsonAsync(response, HttpStatusCode.BadGateway);

        Assert.Equal("wms.intelligence.ai_invalid_answer", problem.GetProperty("code").GetString());
        Assert.DoesNotContain("Faster", problem.GetRawText(), StringComparison.Ordinal);
        var log = await JsonAsync(await world.Client.GetAsync(LogUrl(world.Site.Warehouse), Ct), HttpStatusCode.OK);
        var entry = Assert.Single(log.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("InvalidAnswer", entry.GetProperty("status").GetString());
        Assert.Equal("wms.intelligence.ai_invalid_answer", entry.GetProperty("errorCode").GetString());
        Assert.Empty(entry.GetProperty("lines").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("suggestion").ValueKind);
        Assert.Equal(
            1, await CountAuditEntriesAsync(world.Factory, "wms.intelligence.ai_called", entry.GetProperty("id").GetString()!));
        Assert.Equal(
            0, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.intelligence_ai_requests WHERE answer IS NOT NULL"));
    }

    // Criterio 3: la prueba sobre el texto enviado.
    [Fact]
    public async Task NothingPersonalTravelsToTheAi()
    {
        await using var world = await ArrangeAsync();
        const string ProductMark = "Marcador Pérez 3104567890";
        const string WarehouseMark = "Bodega Rodríguez Hermanos";
        var site = world.Site;
        await ExecuteAsync(
            world.Database,
            "UPDATE catalog.products SET name = @name || ' ' || id::text WHERE tenant_id = @t",
            ("name", ProductMark),
            ("t", site.Setup.TenantId));
        await ExecuteAsync(
            world.Database, "UPDATE wms.warehouses SET name = @name WHERE id = @id", ("name", WarehouseMark), ("id", site.Warehouse));
        var proposal = await CalculateAsync(world.Client, site.Warehouse);
        var proposalId = proposal.GetProperty("id").GetGuid();
        // La propuesta que se explica sí trae los nombres: es lo que no puede salir hacia la IA.
        Assert.Contains("Marcador", proposal.GetRawText(), StringComparison.Ordinal);
        var memberId = await ScalarAsync<Guid>(
            world.Database, "SELECT created_by FROM wms.relocation_proposals WHERE id = @id", ("id", proposalId));

        await JsonAsync(await RecommendAsync(world.Client, site.Warehouse), HttpStatusCode.OK);
        await JsonAsync(await ExplainAsync(world.Client, site.Warehouse, proposalId), HttpStatusCode.OK);
        await JsonAsync(await AskAsync(world.Client, site.Warehouse), HttpStatusCode.OK);

        var asks = world.Ai.Asks.ToList();
        Assert.Equal(3, asks.Count);
        Guid[] ids =
        [
            site.Setup.TenantId, site.Warehouse, site.Fast, site.Slow, site.Idle, site.Setup.OwnerId, memberId, Guid.Parse(SubjectId),
            site.Near1A, site.Far1B, proposalId,
        ];
        foreach (var ask in asks)
        {
            var sent = string.Join('\n', ask.Purpose, ask.Instructions, ask.InputJson, ask.Question, ask.OutputSchemaJson);
            foreach (var text in new[]
            {
                "Marcador", "Pérez", "P\\u00E9rez", "3104567890", "Rodr", "Hermanos", "Producto lento", "Producto quieto", "Caller",
                "@example.com", "wms-api-tests", "Wms API Tests",
            })
            {
                Assert.DoesNotContain(text, sent, StringComparison.OrdinalIgnoreCase);
            }

            foreach (var id in ids)
            {
                Assert.DoesNotContain(id.ToString("D"), sent, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(id.ToString("N"), sent, StringComparison.OrdinalIgnoreCase);
            }

            Assert.DoesNotMatch(
                new Regex("[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}", RegexOptions.IgnoreCase), sent);
        }
    }

    [Fact]
    public async Task TheQuestionTravelsRedacted()
    {
        await using var world = await ArrangeAsync();

        await JsonAsync(
            await AskAsync(world.Client, world.Site.Warehouse, "Avísale a ana@example.com al 310 456 7890"), HttpStatusCode.OK);

        const string Redacted = "Avísale a [correo omitido] al [número omitido]";
        Assert.Equal(Redacted, Assert.Single(world.Ai.Asks).Question);
        Assert.Equal(Redacted, await ScalarAsync<string>(world.Database, "SELECT question FROM wms.intelligence_ai_requests"));
    }

    // Criterio 4.
    [Fact]
    public async Task WithoutAProviderKeyStatusSaysNoProviderKeyAndEveryAiRouteIs422()
    {
        await using var world = await ArrangeAsync();
        var proposal = (await CalculateAsync(world.Client, world.Site.Warehouse)).GetProperty("id").GetGuid();
        world.Ai.Availability = new WarehouseAiAvailability(false, "no_provider_key");

        var status = await JsonAsync(await world.Client.GetAsync(StatusUrl(world.Site.Warehouse), Ct), HttpStatusCode.OK);

        Assert.False(status.GetProperty("available").GetBoolean());
        Assert.Equal("no_provider_key", status.GetProperty("reason").GetString());
        foreach (var response in new[]
        {
            await RecommendAsync(world.Client, world.Site.Warehouse),
            await ExplainAsync(world.Client, world.Site.Warehouse, proposal),
            await AskAsync(world.Client, world.Site.Warehouse),
        })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("wms.intelligence.ai_unavailable", await CodeOfAsync(response));
        }

        Assert.Empty(world.Ai.Asks);
        Assert.Equal(0, await RowsAsync(world.Database, "intelligence_ai_requests"));
    }

    [Fact]
    public async Task WithTheModuleOffStatusSaysModuleOff()
    {
        await using var world = await ArrangeAsync();
        var available = await JsonAsync(await world.Client.GetAsync(StatusUrl(world.Site.Warehouse), Ct), HttpStatusCode.OK);
        world.Ai.Availability = new WarehouseAiAvailability(false, "module_off");

        var off = await JsonAsync(await world.Client.GetAsync(StatusUrl(world.Site.Warehouse), Ct), HttpStatusCode.OK);

        Assert.True(available.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, available.GetProperty("reason").ValueKind);
        Assert.Equal("module_off", off.GetProperty("reason").GetString());
    }

    // Criterio 5.
    [Fact]
    public async Task EachCallIsInTheLogAndInTheAudit()
    {
        await using var world = await ArrangeAsync();
        var proposal = (await CalculateAsync(world.Client, world.Site.Warehouse)).GetProperty("id").GetGuid();

        var recommendation = await JsonAsync(await RecommendAsync(world.Client, world.Site.Warehouse), HttpStatusCode.OK);
        var explanation = await JsonAsync(await ExplainAsync(world.Client, world.Site.Warehouse, proposal), HttpStatusCode.OK);
        var answer = await JsonAsync(await AskAsync(world.Client, world.Site.Warehouse), HttpStatusCode.OK);

        var log = await JsonAsync(await world.Client.GetAsync(LogUrl(world.Site.Warehouse), Ct), HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, log.GetProperty("nextCursor").ValueKind);
        var items = log.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["Question", "Explanation", "Recommendation"], items.Select(item => item.GetProperty("kind").GetString()));
        Assert.Equal(
            new[] { answer, explanation, recommendation }.Select(dto => dto.GetProperty("aiRequestId").GetGuid()),
            items.Select(item => item.GetProperty("id").GetGuid()));
        foreach (var item in items)
        {
            Assert.Equal("Ok", item.GetProperty("status").GetString());
            Assert.Equal("Caller", item.GetProperty("memberName").GetString());
            Assert.NotEqual(Guid.Empty, item.GetProperty("memberId").GetGuid());
            Assert.Equal(JsonValueKind.String, item.GetProperty("createdAt").ValueKind);
            Assert.Equal(JsonValueKind.String, item.GetProperty("completedAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("errorCode").ValueKind);
            Assert.Equal("anthropic", item.GetProperty("provider").GetString());
            Assert.Equal("claude-curated", item.GetProperty("model").GetString());
            Assert.Equal(
                1, await CountAuditEntriesAsync(world.Factory, "wms.intelligence.ai_called", item.GetProperty("id").GetString()!));
        }

        Assert.Equal("¿Dónde pierdo más tiempo?", items[0].GetProperty("question").GetString());
        Assert.Equal(["El pasillo AI-2 concentra el recorrido."], LinesOf(items[0]));
        Assert.Equal("Ergonomics", items[0].GetProperty("suggestion").GetProperty("params").GetProperty("objective").GetString());
        Assert.Equal("Ergonomics", answer.GetProperty("suggestedAction").GetProperty("params").GetProperty("objective").GetString());
        Assert.Equal(proposal, items[1].GetProperty("proposalId").GetGuid());
        Assert.Equal(["Mueve primero lo de clase A."], LinesOf(items[1]));
        Assert.Equal(
            ["Mueve primero lo de clase A."],
            explanation.GetProperty("paragraphs").EnumerateArray().Select(line => line.GetString()));
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("suggestion").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("question").ValueKind);
        Assert.Equal(["Acerca lo que más rota.", "Deja libres los niveles altos."], LinesOf(items[2]));
        Assert.Equal(7, items[2].GetProperty("suggestion").GetProperty("params").GetProperty("maxMoves").GetInt32());
        Assert.Equal(1, await RowsAsync(world.Database, "relocation_proposals"));
    }

    private static IEnumerable<string?> LinesOf(JsonElement entry) =>
        entry.GetProperty("lines").EnumerateArray().Select(line => line.GetString());

    [Fact]
    public async Task TheMemberLimitAnswers429WithRetryAfterSeconds()
    {
        await using var world = await ArrangeAsync(services => services.AddSingleton(new IntelligenceAiLimits(2, 100)));
        await JsonAsync(await AskAsync(world.Client, world.Site.Warehouse), HttpStatusCode.OK);
        await JsonAsync(await AskAsync(world.Client, world.Site.Warehouse), HttpStatusCode.OK);

        var response = await AskAsync(world.Client, world.Site.Warehouse);
        var problem = await JsonAsync(response, HttpStatusCode.TooManyRequests);

        Assert.Equal("wms.intelligence.ai_rate_limited", problem.GetProperty("code").GetString());
        Assert.InRange(problem.GetProperty("retryAfterSeconds").GetInt32(), 1, 3600);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal(2, world.Ai.Asks.Count);
        Assert.Equal(2, await RowsAsync(world.Database, "intelligence_ai_requests"));
    }

    [Fact]
    public async Task AReaderCanAskAndExplainButNotRecommend()
    {
        await using var world = await ArrangeAsync();
        var proposal = (await CalculateAsync(world.Client, world.Site.Warehouse)).GetProperty("id").GetGuid();
        using var reader = OperatingProfileTestSupport.CreateIntelligenceReader(world.Factory);

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(StatusUrl(world.Site.Warehouse), Ct)).StatusCode);
        await JsonAsync(await AskAsync(reader, world.Site.Warehouse), HttpStatusCode.OK);
        await JsonAsync(await ExplainAsync(reader, world.Site.Warehouse, proposal), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(LogUrl(world.Site.Warehouse), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await RecommendAsync(reader, world.Site.Warehouse)).StatusCode);
        Assert.Equal(2, world.Ai.Asks.Count);
    }

    [Fact]
    public async Task AnotherTenantOrWarehouseIs403()
    {
        await using var world = await ArrangeAsync();
        var client = world.Client;
        var warehouse = world.Site.Warehouse;
        var unknown = Guid.CreateVersion7();

        foreach (var response in new[]
        {
            await client.GetAsync(StatusUrl(warehouse, OtherTenantId), Ct),
            await client.GetAsync(StatusUrl(unknown), Ct),
            await client.SendAsync(Post(RecommendationUrl(warehouse, OtherTenantId)), Ct),
            await RecommendAsync(client, unknown),
            await client.SendAsync(Post(ExplanationUrl(warehouse, unknown, OtherTenantId)), Ct),
            await ExplainAsync(client, unknown, unknown),
            await client.SendAsync(Post(QuestionsUrl(warehouse, OtherTenantId), new { question = "¿Qué pasa?" }), Ct),
            await AskAsync(client, unknown),
            await client.GetAsync(LogUrl(warehouse, tenantId: OtherTenantId), Ct),
            await client.GetAsync(LogUrl(unknown), Ct),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }

        Assert.Empty(world.Ai.Asks);
    }

    [Fact]
    public async Task ExplainingAnotherWarehousesProposalIs404()
    {
        await using var world = await ArrangeAsync();
        var proposal = (await CalculateAsync(world.Client, world.Site.Warehouse)).GetProperty("id").GetGuid();
        var other = await CreateWarehouseAsync(world.Site.Setup.Manager, "MED");

        var response = await ExplainAsync(world.Client, other.Id, proposal);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("wms.relocation.proposal_not_found", await CodeOfAsync(response));
        Assert.Empty(world.Ai.Asks);
    }

    [Fact]
    public async Task ABlankQuestionIs422WithItsField()
    {
        await using var world = await ArrangeAsync();

        foreach (var question in new[] { "   ", "​​​", null })
        {
            var problem = await JsonAsync(
                await AskAsync(world.Client, world.Site.Warehouse, question), HttpStatusCode.UnprocessableEntity);

            Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
            Assert.Equal(["question"], OperatingProfileTestSupport.ErrorKeysOf(problem));
        }

        Assert.Empty(world.Ai.Asks);
    }

    [Fact]
    public async Task TheLogPagesWithItsCursor()
    {
        await using var world = await ArrangeAsync();
        await JsonAsync(await AskAsync(world.Client, world.Site.Warehouse), HttpStatusCode.OK);
        // Cincuenta filas más, anteriores a la que hizo la API.
        await ExecuteAsync(
            world.Database,
            """
            INSERT INTO wms.intelligence_ai_requests
                (id, tenant_id, warehouse_id, kind, status, member_id, question, created_at)
            SELECT gen_random_uuid(), tenant_id, warehouse_id, 'Question', 'Pending', member_id, 'anterior ' || n,
                   created_at - make_interval(secs => n)
            FROM wms.intelligence_ai_requests CROSS JOIN generate_series(1, 50) AS n
            """);

        var first = await JsonAsync(await world.Client.GetAsync(LogUrl(world.Site.Warehouse), Ct), HttpStatusCode.OK);
        var second = await JsonAsync(
            await world.Client.GetAsync(LogUrl(world.Site.Warehouse, first.GetProperty("nextCursor").GetString()), Ct),
            HttpStatusCode.OK);
        var invalid = await JsonAsync(
            await world.Client.GetAsync(LogUrl(world.Site.Warehouse, "no-es-un-cursor"), Ct), HttpStatusCode.UnprocessableEntity);

        Assert.Equal(50, first.GetProperty("items").GetArrayLength());
        var last = Assert.Single(second.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("anterior 50", last.GetProperty("question").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        Assert.Equal(["cursor"], OperatingProfileTestSupport.ErrorKeysOf(invalid));
    }
}
