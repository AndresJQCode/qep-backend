using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.RelocationTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §4 a §6: calcular y leer una propuesta por HTTP.</summary>
public sealed partial class RelocationProposalApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Criterio 1.
    [Fact]
    public async Task CalculatingCreatesNoTaskAndMovesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);
        var before = await InventoryOfAsync(database);

        var response = await client.SendAsync(
            Post(ProposalsUrl(site.Warehouse), ProposalBody(), Guid.NewGuid().ToString()), Ct);
        var proposal = await JsonAsync(response, HttpStatusCode.Created);

        Assert.Equal(before, await InventoryOfAsync(database));
        var id = proposal.GetProperty("id").GetGuid();
        Assert.Equal(ProposalUrl(site.Warehouse, id), response.Headers.Location?.ToString());
        Assert.Equal("Draft", proposal.GetProperty("status").GetString());
        Assert.Equal("Rules", proposal.GetProperty("origin").GetString());
        Assert.Equal("LessTravel", proposal.GetProperty("params").GetProperty("objective").GetString());
        Assert.Equal("All", proposal.GetProperty("params").GetProperty("scope").GetString());
        Assert.Equal(10, proposal.GetProperty("params").GetProperty("maxMoves").GetInt32());
        Assert.False(proposal.GetProperty("rules").GetProperty("comfortLevelsOnly").GetBoolean());
        Assert.False(proposal.GetProperty("rules").GetProperty("sameAisleOnly").GetBoolean());
        Assert.Equal(2, proposal.GetProperty("validCount").GetInt32());
        Assert.Equal(1, proposal.GetProperty("basedOnProfileVersion").GetInt32());
        Assert.Equal(10, proposal.GetProperty("windowDays").GetInt32());
        Assert.Equal("Dock", proposal.GetProperty("travelOrigin").GetString());
        Assert.Equal(JsonValueKind.Null, proposal.GetProperty("resolvedAt").ValueKind);
        Assert.Equal(
            TimeSpan.FromHours(24),
            proposal.GetProperty("expiresAt").GetDateTimeOffset() - proposal.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(93.15m, proposal.GetProperty("before").GetProperty("metersPerLine").GetDecimal());
        Assert.Equal(13.00m, proposal.GetProperty("after").GetProperty("metersPerLine").GetDecimal());
        Assert.Equal(50.0m, proposal.GetProperty("after").GetProperty("classAInGoldenZonePct").GetDecimal());

        Assert.Equal([(site.Far1B, site.Near2A), (site.Far3A, site.Near3A)], RouteOf(proposal));
        var first = MovesOf(proposal)[0];
        Assert.Equal(JsonValueKind.Null, first.GetProperty("handlingUnitId").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("handlingUnitCode").ValueKind);
        Assert.Equal(site.Fast, first.GetProperty("variantId").GetGuid());
        Assert.Equal("Producto", first.GetProperty("productName").GetString());
        Assert.Equal(JsonValueKind.String, first.GetProperty("variantName").ValueKind);
        Assert.Equal("RK-2-L1-B2", first.GetProperty("fromLocationCode").GetString());
        Assert.Equal("RK-1-L2-B1", first.GetProperty("toLocationCode").GetString());
        Assert.True(first.GetProperty("valid").GetBoolean());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("rejection").ValueKind);
        Assert.Equal(82.00m, first.GetProperty("savedMetersPerDay").GetDecimal());
        Assert.Equal(6m, first.GetProperty("units").GetDecimal());
        Assert.Equal("A", first.GetProperty("abcClass").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("taskId").ValueKind);

        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.relocation.created", id.ToString()));
        var read = await ReadProposalAsync(client, site.Warehouse, id);
        Assert.Equal("Draft", read.GetProperty("status").GetString());
        Assert.Equal(proposal.GetProperty("moves").GetRawText(), read.GetProperty("moves").GetRawText());
    }

    // Criterio 2.
    [Fact]
    public async Task TheSameDataAndParametersGiveTheSameProposal()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);

        var first = await CalculateAsync(client, site.Warehouse);
        var second = await CalculateAsync(client, site.Warehouse);

        Assert.NotEqual(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        foreach (var name in new[] { "moves", "before", "after" })
        {
            Assert.Equal(first.GetProperty(name).GetRawText(), second.GetProperty(name).GetRawText());
        }
    }

    // Criterio 3.
    [Fact]
    public async Task ComfortLevelsOnlyKeepsEveryDestinationInComfortLevels()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);

        var proposal = await CalculateAsync(client, site.Warehouse, ProposalBody(comfortLevelsOnly: true));

        Assert.True(proposal.GetProperty("rules").GetProperty("comfortLevelsOnly").GetBoolean());
        Assert.Equal(2, proposal.GetProperty("validCount").GetInt32());
        Assert.All(RouteOf(proposal), route => Assert.Contains(route.To, site.ComfortBins));
    }

    [Fact]
    public async Task SameAisleOnlyKeepsEveryDestinationInItsAisle()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);

        var proposal = await CalculateAsync(client, site.Warehouse, ProposalBody(sameAisleOnly: true));

        Assert.True(proposal.GetProperty("rules").GetProperty("sameAisleOnly").GetBoolean());
        Assert.NotEmpty(RouteOf(proposal));
        Assert.All(RouteOf(proposal), route =>
        {
            Assert.Contains(route.From, site.Aisle2Bins);
            Assert.Contains(route.To, site.Aisle2Bins);
        });
    }

    [Fact]
    public async Task WithoutLayoutIs422NoLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory, withLayout: false);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);

        var response = await client.SendAsync(
            Post(ProposalsUrl(site.Warehouse), ProposalBody(), Guid.NewGuid().ToString()), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.relocation.no_layout", await CodeOfAsync(response));
    }

    [Fact]
    public async Task WithoutActiveProfileIs422NoActiveProfile()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);

        var response = await client.SendAsync(
            Post(ProposalsUrl(site.Warehouse), ProposalBody(), Guid.NewGuid().ToString()), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.relocation.no_active_profile", await CodeOfAsync(response));
        Assert.Equal(0, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.relocation_proposals"));
    }

    [Fact]
    public async Task AnInvalidBodyIs422ValidationFailedWithItsField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);

        var response = await client.SendAsync(
            Post(ProposalsUrl(site.Warehouse), ProposalBody("Faster", "Everything", 201), Guid.NewGuid().ToString()), Ct);
        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.Equal(["MaxMoves", "Objective", "Scope"], OperatingProfileTestSupport.ErrorKeysOf(problem));
    }

    [Fact]
    public async Task CalculatingWithoutIdempotencyKeyIs428()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);

        var response = await client.SendAsync(Post(ProposalsUrl(site.Warehouse), ProposalBody()), Ct);

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal("wms.idempotency_key_required", await CodeOfAsync(response));
    }

    [Fact]
    public async Task TheSameKeyRepeatsTheResponseAndWithAnotherBodyIs409Reused()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);
        var key = Guid.NewGuid().ToString();

        var first = await JsonAsync(
            await client.SendAsync(Post(ProposalsUrl(site.Warehouse), ProposalBody(), key), Ct), HttpStatusCode.Created);
        var repeated = await JsonAsync(
            await client.SendAsync(Post(ProposalsUrl(site.Warehouse), ProposalBody(), key), Ct), HttpStatusCode.OK);
        var reused = await client.SendAsync(Post(ProposalsUrl(site.Warehouse), ProposalBody(maxMoves: 1), key), Ct);

        Assert.Equal(first.GetProperty("id").GetGuid(), repeated.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal("wms.idempotency_key_reused", await CodeOfAsync(reused));
        Assert.Equal(1, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.relocation_proposals"));
    }

    [Fact]
    public async Task GetOfAnotherWarehousesProposalIs404AndAnotherTenantsRouteIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        var other = await CreateWarehouseAsync(site.Setup.Manager, "MED");
        using var client = CreatePlanner(factory);
        var id = (await CalculateAsync(client, site.Warehouse)).GetProperty("id").GetGuid();

        var elsewhere = await client.GetAsync(ProposalUrl(other.Id, id), Ct);
        var unknown = await client.GetAsync(ProposalUrl(site.Warehouse, Guid.CreateVersion7()), Ct);

        foreach (var response in new[] { elsewhere, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("wms.relocation.proposal_not_found", await CodeOfAsync(response));
        }

        foreach (var response in new[]
        {
            await client.GetAsync($"{ProposalsUrl(site.Warehouse, OtherTenantId)}/{id}", Ct),
            await client.GetAsync(ProposalUrl(Guid.CreateVersion7(), id), Ct),
            await client.SendAsync(
                Post(ProposalsUrl(site.Warehouse, OtherTenantId), ProposalBody(), Guid.NewGuid().ToString()), Ct),
            await client.SendAsync(
                Post(ProposalsUrl(Guid.CreateVersion7()), ProposalBody(), Guid.NewGuid().ToString()), Ct),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }
    }

    [Fact]
    public async Task AReaderCanGetButNotCalculate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var planner = CreatePlanner(factory);
        using var reader = OperatingProfileTestSupport.CreateIntelligenceReader(factory);
        var id = (await CalculateAsync(planner, site.Warehouse)).GetProperty("id").GetGuid();

        var read = await reader.GetAsync(ProposalUrl(site.Warehouse, id), Ct);
        var calculate = await reader.SendAsync(
            Post(ProposalsUrl(site.Warehouse), ProposalBody(), Guid.NewGuid().ToString()), Ct);

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, calculate.StatusCode);
    }

    [Fact]
    public async Task AGetShowsStaleWithoutWritingWhenExpiredOrTheLayoutChanged()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);
        var expired = (await CalculateAsync(client, site.Warehouse)).GetProperty("id").GetGuid();
        var redrawn = (await CalculateAsync(client, site.Warehouse)).GetProperty("id").GetGuid();
        await ExecuteAsync(
            database, "UPDATE wms.relocation_proposals SET expires_at = now() - interval '1 minute' WHERE id = @id", ("id", expired));

        var first = await ReadProposalAsync(client, site.Warehouse, expired);
        await ExecuteAsync(database, "UPDATE wms.warehouse_layouts SET version = version + 1 WHERE warehouse_id = @w", ("w", site.Warehouse));
        var second = await ReadProposalAsync(client, site.Warehouse, redrawn);

        Assert.Equal("Stale", first.GetProperty("status").GetString());
        Assert.Equal("Stale", second.GetProperty("status").GetString());
        Assert.Equal(2, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.relocation_proposals WHERE status = 'Draft'"));
    }

    [Fact]
    public async Task FiveThousandBinsAnswerWithoutAQueryPerBin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        // Cinco mil copias vacías de un bin de la estantería 1, con su código y su ruta.
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.locations
            SELECT copy.*
            FROM wms.locations source
            CROSS JOIN generate_series(1, 5000) AS n
            CROSS JOIN LATERAL jsonb_populate_record(
                source,
                jsonb_build_object('id', gen_random_uuid(), 'code', 'Z-' || lpad(n::text, 5, '0'), 'path', source.path || '-' || n)) AS copy
            WHERE source.id = @bin
            """,
            ("bin", site.Near1B));
        using var client = CreatePlanner(factory);
        var watch = Stopwatch.StartNew();

        var proposal = await CalculateAsync(client, site.Warehouse);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
        Assert.Equal(2, proposal.GetProperty("validCount").GetInt32());
    }
}
