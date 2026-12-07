using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>El lector del historial de <c>facts</c> (spec 2026-12-07 §7) contra el esquema migrado: amarra los nombres de columna del SQL
/// (renombrar una compila y rompe) y los filtros de la ventana, de lo cancelado y de la urgencia.</summary>
public sealed class OperatingProfileFactsReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OutboundOrder Released(LedgerSetup s, DateTimeOffset at, params (Guid Variant, decimal Quantity)[] lines) =>
        OutboundOrder.Release(
            s.TenantId,
            s.WarehouseId,
            s.OwnerId,
            Guid.CreateVersion7(),
            "PED-" + Guid.NewGuid().ToString("N")[..6],
            null,
            null,
            "Manual",
            1,
            null,
            OutboundReleaseVia.Supervisor,
            Guid.CreateVersion7(),
            [.. lines.Select(line => new OutboundLineSnapshot(Guid.CreateVersion7(), line.Variant, line.Quantity, true))],
            at);

    [Fact]
    public async Task TheReaderReadsTheMigratedSchema()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var now = DateTimeOffset.UtcNow;
        var (v1, v2) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        // Cuentan: A (dos líneas, la primera de la ventana, con un Pick urgente) y B (una línea, la segunda variante repetida).
        var a = Released(s, now.AddDays(-10), (v1, 2m), (v2, 3m));
        var b = Released(s, now.AddDays(-2), (v1, 5m));
        // No cuentan: una cancelada, una liberada hace 100 días y una con una línea cancelada (la línea no cuenta, el pedido sí).
        var cancelled = Released(s, now.AddDays(-1), (v1, 7m));
        cancelled.Cancel("prueba", now);
        var old = Released(s, now.AddDays(-100), (v1, 11m));
        var withCancelledLine = Released(s, now.AddDays(-3), (v1, 13m), (v2, 17m));

        await using (var save = factory.Services.CreateAsyncScope())
        {
            var orders = save.ServiceProvider.GetRequiredService<IOutboundOrderRepository>();
            foreach (var order in new[] { a, b, cancelled, old, withCancelledLine })
            {
                orders.Add(order);
            }

            var pick = WarehouseTask.CreatePick(
                s.TenantId,
                $"T-{Guid.NewGuid():N}"[..32],
                new WarehouseId(s.WarehouseId),
                new OwnerId(s.OwnerId),
                [WarehouseTaskLine.CreatePick(s.VariantId, null, new LocationId(s.BinA), 2m, null)],
                a.Id,
                null,
                now);
            pick.ChangePriority(5, true, Guid.CreateVersion7(), now);
            save.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().Add(pick);
            await save.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await ExecuteAsync(
            database,
            "UPDATE wms.outbound_order_lines SET line_status = 'Cancelled' WHERE outbound_order_id = @o AND variant_id = @v",
            ("o", withCancelledLine.Id),
            ("v", v2));

        await using var scope = factory.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IOperatingProfileFactsReader>();

        var sample = await reader.ReadAsync(s.TenantId, s.WarehouseId, now.AddDays(-90), now.AddMinutes(1), Ct);

        // A, B y la de la línea cancelada: 3 pedidos; líneas 2 + 1 + 1; unidades 2 + 3 + 5 + 13; urgentes: sólo A.
        Assert.Equal(3, sample.Orders);
        Assert.Equal(a.ReleasedAt, sample.FirstReleasedAt);
        Assert.Equal(4, sample.Lines);
        Assert.Equal(23m, sample.Units);
        Assert.Equal(1, sample.UrgentOrders);
        // v1 tiene tres líneas (A, B y la de la línea cancelada) y v2 una (la de A): una cifra por variante.
        Assert.Equal([1, 3], sample.LinesPerVariant.Order().ToArray());

        // Otro tenant y una ventana sin pedidos no leen nada.
        var elsewhere = await reader.ReadAsync(Guid.CreateVersion7(), s.WarehouseId, now.AddDays(-90), now.AddMinutes(1), Ct);
        Assert.Equal((0, null, 0, 0m, 0, 0), (elsewhere.Orders, elsewhere.FirstReleasedAt, elsewhere.Lines, elsewhere.Units, elsewhere.UrgentOrders, elsewhere.LinesPerVariant.Count));
        var outside = await reader.ReadAsync(s.TenantId, s.WarehouseId, now.AddDays(-400), now.AddDays(-200), Ct);
        Assert.Equal(0, outside.Orders);
    }
}
