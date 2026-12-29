using BuildingBlocks.Application.Realtime;
using Microsoft.AspNetCore.SignalR.Client;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T4 §9, corte 4, contra el hub real: las tareas <c>Putaway</c> de un mismo commit (las que genera la confirmación de
/// una recepción) avisan a la bodega una sola vez, como cualquier otra tarea (spec WMS 2026-11-28 §4.2).</summary>
public sealed class PutawayRealtimeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WarehouseTask NewPutaway(LedgerSetup s) =>
        WarehouseTask.CreatePutaway(
            s.TenantId,
            $"T-{Guid.NewGuid():N}"[..32],
            new WarehouseId(s.WarehouseId),
            new OwnerId(s.OwnerId),
            [WarehouseTaskLine.CreatePutaway(s.VariantId, null, new LocationId(s.Receiving), 1)],
            TaskSourceType.Receipt,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);

    // Host propio: usa el hub o la presencia.
    [Fact]
    public async Task OneWarehouseNoticePerCommit()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (console, received) = await StartAsync(factory, TenantId, SubjectId);
        await using var _c = console;
        await console.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(s.WarehouseId), Ct);
        await WaitUntilDeliveredToTopicAsync(factory, s.TenantId, s.WarehouseId, received);

        await SaveAsync(factory, NewPutaway(s), NewPutaway(s), NewPutaway(s));

        await received.WaitForWarehouseAsync(s.WarehouseId);
        // La ventana del coalescedor es de 1 s: se deja correr antes de contar.
        await Task.Delay(TimeSpan.FromMilliseconds(1600), Ct);
        Assert.Single(received.Warehouses(), id => id == s.WarehouseId);
    }
}
