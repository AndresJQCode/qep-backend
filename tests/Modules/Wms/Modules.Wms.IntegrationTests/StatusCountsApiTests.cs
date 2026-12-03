using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>G-9: <c>counts</c> en <c>GET /tasks</c> y <c>GET /adjustments</c> para las pestañas: todos los estados, también en cero, con los
/// filtros de la lista salvo <c>status</c>.</summary>
public sealed class StatusCountsApiTests
{
    private static readonly string[] AdjustmentCountKeys = ["Proposed", "Approved", "Posted", "Rejected", "all"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TaskCountsIgnoreTheStatusFilterAndComeCompleteInZero()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination)]));
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination)]));
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination)], publish: false));
        var toCancel = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination)]));
        await ActionAsync(s.Manager, toCancel.Id, "cancel", new { reason = "no hace falta", version = toCancel.Version });

        var all = await ReadAsync<TaskPageDto>(await s.Manager.GetAsync($"{TasksUrl()}?warehouseId={s.WarehouseId}", Ct));
        var onlyReady = await ReadAsync<TaskPageDto>(
            await s.Manager.GetAsync($"{TasksUrl()}?warehouseId={s.WarehouseId}&status=Ready&pageSize=1", Ct));

        var expected = new TaskStatusCountsDto(
            Planned: 1, Ready: 2, Assigned: 0, InProgress: 0, Done: 0, Cancelled: 1, Blocked: 0, NeedsRecovery: 0, All: 4);
        Assert.Equal(expected, all.Counts);
        Assert.Equal(expected, onlyReady.Counts);
        Assert.Equal(2, onlyReady.TotalCount);
        Assert.Single(onlyReady.Items);
    }

    [Fact]
    public async Task TaskCountsHonorTheTypeAndAssigneeFilters()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (operatorId, _) = await SeedOperatorAsync(factory);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination)], assignTo: operatorId));
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination)]));

        var mine = await ReadAsync<TaskPageDto>(
            await s.Manager.GetAsync($"{TasksUrl()}?assignedMemberId={operatorId}&type=Move", Ct));
        var counts = mine.Counts;

        Assert.Equal(new TaskStatusCountsDto(0, 0, 1, 0, 0, 0, 0, 0, 1), counts);
    }

    [Fact]
    public async Task AdjustmentCountsIgnoreTheStatusFilterAndComeCompleteInZero()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await AdjustmentTestSupport.ProposeAsync(s.Manager, AdjustmentTestSupport.Body(s, [AdjustmentTestSupport.Line(s.BinA, s.VariantId, 1)]));
        await AdjustmentTestSupport.ProposeAsync(
            s.Manager, AdjustmentTestSupport.Body(s, [AdjustmentTestSupport.Line(s.BinA, s.VariantId, 2)], autoApprove: true));

        var all = await ReadAsync<AdjustmentPageDto>(await s.Manager.GetAsync($"{WmsUrl()}/adjustments?warehouseId={s.WarehouseId}", Ct));
        var onlyProposed = await ReadAsync<AdjustmentPageDto>(
            await s.Manager.GetAsync($"{WmsUrl()}/adjustments?status=Proposed", Ct));

        var expected = new AdjustmentStatusCountsDto(Proposed: 1, Approved: 1, Posted: 0, Rejected: 0, All: 2);
        Assert.Equal(expected, all.Counts);
        Assert.Equal(expected, onlyProposed.Counts);
        Assert.Equal(1, onlyProposed.TotalCount);
    }

    [Fact]
    public async Task AnEmptyTenantStillReturnsEveryKeyInZero()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await s.Manager.GetAsync($"{WmsUrl()}/adjustments?warehouseId={s.WarehouseId}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var counts = document.RootElement.GetProperty("counts");
        Assert.Equal(
            AdjustmentCountKeys,
            counts.EnumerateObject().Select(property => property.Name));
        Assert.All(counts.EnumerateObject(), property => Assert.Equal(0, property.Value.GetInt32()));
    }
}
