using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.RelocationTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §4.2: confirmar una recomendación de la IA.</summary>
public sealed partial class RelocationProposalApiTests
{
    private static readonly string[] RecommendedLines = ["Acerca lo que más rota.", "Deja libres los niveles altos."];

    private static object AiBody(Guid aiRequestId, int maxMoves = 10) => new
    {
        objective = "LessTravel",
        scope = "All",
        maxMoves,
        rules = new { comfortLevelsOnly = false, sameAisleOnly = false },
        origin = "AiAssisted",
        aiRequestId,
    };

    private static async Task<Guid> RecommendationAsync(HttpClient client, Guid warehouseId) =>
        (await JsonAsync(
            await client.SendAsync(Post($"{ProposalsUrl(warehouseId)}/recommendation"), Ct), HttpStatusCode.OK))
        .GetProperty("aiRequestId").GetGuid();

    // Host propio: cambia servicios del contenedor.
    private static async Task<(TestDatabase Database, QepApiFactory Factory, Site Site, HttpClient Client, FakeWarehouseAiAnalyst Ai)>
        ArrangeAiAsync()
    {
        var ai = new FakeWarehouseAiAnalyst();
        var (database, factory) = await OpenAsync(configureServices: ai.Register);
        return await DisposeOnFailureAsync(() => DisposeHostAsync(factory, database), async () =>
        {
            var site = await ArrangeSiteAsync(database, factory);
            await ActivateProfileAsync(factory, site);
            return (database, factory, site, CreatePlanner(factory), ai);
        });
    }

    private static IEnumerable<string?> ExplanationOf(JsonElement proposal) =>
        proposal.GetProperty("aiExplanation").EnumerateArray().Select(line => line.GetString());

    [Fact]
    public async Task AnAiAssistedProposalKeepsTheExplanationOfItsRecommendation()
    {
        var (database, factory, site, client, _) = await ArrangeAiAsync();
        await using var d = database;
        using var f = factory;
        using var c = client;
        var requestId = await RecommendationAsync(client, site.Warehouse);

        // La persona ajusta el máximo antes de confirmar: mandan los parámetros del cuerpo (DV-9).
        var created = await CalculateAsync(client, site.Warehouse, AiBody(requestId, maxMoves: 1));
        var id = created.GetProperty("id").GetGuid();
        var read = await ReadProposalAsync(client, site.Warehouse, id);
        var rules = await CalculateAsync(client, site.Warehouse);

        foreach (var proposal in new[] { created, read })
        {
            Assert.Equal("AiAssisted", proposal.GetProperty("origin").GetString());
            Assert.Equal(requestId, proposal.GetProperty("aiRequestId").GetGuid());
            Assert.Equal(RecommendedLines, ExplanationOf(proposal));
            Assert.Equal(1, proposal.GetProperty("params").GetProperty("maxMoves").GetInt32());
        }

        Assert.Equal("Rules", rules.GetProperty("origin").GetString());
        Assert.Equal(JsonValueKind.Null, rules.GetProperty("aiExplanation").ValueKind);
        Assert.Equal(JsonValueKind.Null, rules.GetProperty("aiRequestId").ValueKind);
        Assert.Equal(
            $"AiAssisted|{requestId}",
            await ScalarAsync<string>(
                database,
                """
                SELECT (changed_fields::jsonb ->> 'origin') || '|' || (changed_fields::jsonb ->> 'aiRequestId')
                FROM audit.entries WHERE action = 'wms.relocation.created' AND resource_id = @id
                """,
                ("id", id.ToString())));
    }

    [Fact]
    public async Task AnAiAssistedProposalWithAnUnknownFailedOrForeignRequestIs422()
    {
        var (database, factory, site, client, ai) = await ArrangeAiAsync();
        await using var d = database;
        using var f = factory;
        using var c = client;
        var foreign = await RecommendationAsync(client, site.Warehouse);
        var expired = await RecommendationAsync(client, site.Warehouse);
        await ExecuteAsync(
            database,
            "UPDATE wms.intelligence_ai_requests SET created_at = now() - interval '25 hours' WHERE id = @id",
            ("id", expired));
        var question = await JsonAsync(
            await client.SendAsync(
                Post($"{WmsUrl()}/warehouses/{site.Warehouse}/intelligence/questions", new { question = "¿Qué muevo?" }), Ct),
            HttpStatusCode.OK);
        ai.Result = FakeWarehouseAiAnalyst.Ok("""{"answer":["No hace falta mover nada."],"evidence":[],"suggestedAction":null}""");
        var withoutAction = await JsonAsync(
            await client.SendAsync(
                Post($"{WmsUrl()}/warehouses/{site.Warehouse}/intelligence/questions", new { question = "¿Qué muevo?" }), Ct),
            HttpStatusCode.OK);
        ai.Result = FakeWarehouseAiAnalyst.Ok("{}");
        var invalid = await client.SendAsync(Post($"{ProposalsUrl(site.Warehouse)}/recommendation"), Ct);
        Assert.Equal(HttpStatusCode.BadGateway, invalid.StatusCode);
        var failed = await ScalarAsync<Guid>(
            database, "SELECT id FROM wms.intelligence_ai_requests WHERE status = 'InvalidAnswer'");
        var other = await CreateWarehouseAsync(site.Setup.Manager, "MED");
        await ExecuteAsync(
            database, "UPDATE wms.intelligence_ai_requests SET warehouse_id = @w WHERE id = @id", ("w", other.Id), ("id", foreign));

        foreach (var requestId in new[]
        {
            Guid.CreateVersion7(), foreign, expired, failed, withoutAction.GetProperty("aiRequestId").GetGuid(),
        })
        {
            var problem = await JsonAsync(
                await client.SendAsync(Post(ProposalsUrl(site.Warehouse), AiBody(requestId), Guid.NewGuid().ToString()), Ct),
                HttpStatusCode.UnprocessableEntity);

            Assert.Equal("wms.relocation.ai_request_invalid", problem.GetProperty("code").GetString());
            Assert.Equal(["aiRequestId"], OperatingProfileTestSupport.ErrorKeysOf(problem));
        }

        Assert.Equal(0, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.relocation_proposals"));

        // La pregunta cuya respuesta sí propuso una acción sirve, y queda su respuesta como explicación.
        var fromQuestion = await CalculateAsync(client, site.Warehouse, AiBody(question.GetProperty("aiRequestId").GetGuid()));
        Assert.Equal(["El pasillo AI-2 concentra el recorrido."], ExplanationOf(fromQuestion));
    }

    [Fact]
    public async Task AnAiAssistedProposalIsApprovedLikeARulesOne()
    {
        var (database, factory, site, client, _) = await ArrangeAiAsync();
        await using var d = database;
        using var f = factory;
        using var c = client;
        var id = (await CalculateAsync(client, site.Warehouse, AiBody(await RecommendationAsync(client, site.Warehouse))))
            .GetProperty("id").GetGuid();

        var approved = await ApproveAsync(client, site.Warehouse, id);

        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal("AiAssisted", approved.GetProperty("origin").GetString());
        Assert.Equal(RecommendedLines, ExplanationOf(approved));
        Assert.Equal(2, await TaskCountAsync(database));
        Assert.Equal(2, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE type = 'Move'"));
    }
}
