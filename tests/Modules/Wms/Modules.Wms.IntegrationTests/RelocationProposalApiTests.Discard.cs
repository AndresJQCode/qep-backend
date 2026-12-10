using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.RelocationTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.12: descartar una propuesta.</summary>
public sealed partial class RelocationProposalApiTests
{
    private static Task<HttpResponseMessage> DiscardRawAsync(
        HttpClient client, Guid warehouseId, Guid id, string tenantId = TenantId) =>
        client.SendAsync(Post($"{ProposalUrl(warehouseId, id, tenantId)}/discard"), Ct);

    private static Task<string> PreviousStatusAuditedAsync(Testcontainers.PostgreSql.PostgreSqlContainer database, Guid id) =>
        ScalarAsync<string>(
            database,
            "SELECT changed_fields::jsonb ->> 'previousStatus' FROM audit.entries WHERE action = 'wms.relocation.discarded' AND resource_id = @id",
            ("id", id.ToString()));

    // Sin Idempotency-Key (contrato): repetir es 409 y no escribe otra vez.
    [Fact]
    public async Task DiscardingADraftLeavesItDiscardedAndDiscardingTwiceIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;

        var discarded = await JsonAsync(await DiscardRawAsync(client, site.Warehouse, id), HttpStatusCode.OK);
        var again = await DiscardRawAsync(client, site.Warehouse, id);
        var approve = await ApproveRawAsync(client, site.Warehouse, id);

        Assert.Equal("Discarded", discarded.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, discarded.GetProperty("resolvedAt").ValueKind);
        Assert.Equal("Discarded", (await ReadProposalAsync(client, site.Warehouse, id)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("wms.relocation.already_resolved", await CodeOfAsync(again));
        Assert.Equal("wms.relocation.already_resolved", await CodeOfAsync(approve));
        Assert.Equal(0, await TaskCountAsync(database));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.relocation.discarded", id.ToString()));
        Assert.Equal("Draft", await PreviousStatusAuditedAsync(database, id));
    }

    [Fact]
    public async Task DiscardingAnApprovedProposalIs409AlreadyResolved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await ApproveAsync(client, site.Warehouse, id);

        var response = await DiscardRawAsync(client, site.Warehouse, id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.relocation.already_resolved", await CodeOfAsync(response));
        Assert.Equal("Approved", (await ReadProposalAsync(client, site.Warehouse, id)).GetProperty("status").GetString());
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "wms.relocation.discarded", id.ToString()));
    }

    [Fact]
    public async Task DiscardingAStaleProposalLeavesItDiscarded()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await StockAsync(factory, site.Setup, site.Far1B, 1);
        await AssertStaleWithoutTasksAsync(database, client, site.Warehouse, id, 0);

        var discarded = await JsonAsync(await DiscardRawAsync(client, site.Warehouse, id), HttpStatusCode.OK);

        Assert.Equal("Discarded", discarded.GetProperty("status").GetString());
        Assert.Equal("Stale", await PreviousStatusAuditedAsync(database, id));
    }

    [Fact]
    public async Task DiscardNeedsManageAndTheProposalOfThatWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        using var reader = CreateClient(factory, SubjectId, TenantId, WmsPermissions.IntelligenceRead);
        var other = await CreateWarehouseAsync(site.Setup.Manager, "MED");

        var forbidden = await DiscardRawAsync(reader, site.Warehouse, id);
        var elsewhere = await DiscardRawAsync(client, other.Id, id);
        var foreignTenant = await DiscardRawAsync(client, site.Warehouse, id, OtherTenantId);
        var unknownWarehouse = await DiscardRawAsync(client, Guid.CreateVersion7(), id);

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        Assert.Equal("wms.relocation.proposal_not_found", await CodeOfAsync(elsewhere));
        Assert.Equal(HttpStatusCode.Forbidden, foreignTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknownWarehouse.StatusCode);
        Assert.Equal("Draft", (await ReadProposalAsync(client, site.Warehouse, id)).GetProperty("status").GetString());
    }
}
