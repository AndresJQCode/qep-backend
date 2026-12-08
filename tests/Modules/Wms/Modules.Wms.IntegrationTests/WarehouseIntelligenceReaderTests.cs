using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.IntelligenceTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>El lector del historial del diagnóstico y la simulación (spec 2026-12-07 §7) contra el esquema migrado: amarra los nombres de
/// columna del SQL (renombrar una compila y rompe), los filtros de lo cancelado y la zona del día pico.</summary>
public sealed class WarehouseIntelligenceReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<T> ReadAsync<T>(QepApiFactory factory, Func<IWarehouseIntelligenceReader, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<IWarehouseIntelligenceReader>());
    }

    [Fact]
    public async Task TheReaderReadsTheMigratedSchema()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var now = DateTimeOffset.UtcNow;
        var (measured, bare) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await SeedMeasuresAsync(database, s.TenantId, measured, 1.5m, 0.002m, fragile: true);
        var (first, firstPick) = await SeedPickedOrderAsync(
            factory, s, now.AddDays(-3), [new(measured, s.BinA, 2m)], carrier: "Coordinadora", urgent: true);
        var (second, _) = await SeedPickedOrderAsync(factory, s, now.AddDays(-2), [new(measured, s.BinA, 1m), new(bare, s.BinA, 4m)]);
        var (from, to) = (now.AddDays(-90), now.AddMinutes(1));

        var history = await ReadAsync(factory, reader => reader.ReadDiagnosisHistoryAsync(s.TenantId, s.WarehouseId, from, to, Ct));
        var count = await ReadAsync(factory, reader => reader.CountOrdersAsync(s.TenantId, s.WarehouseId, from, to, Ct));
        var orders = await ReadAsync(factory, reader => reader.ListOrdersAsync(s.TenantId, s.WarehouseId, from, to, Ct));
        var lines = await ReadAsync(factory, reader => reader.ListPickLinesAsync(s.TenantId, [first.Id, second.Id], Ct));
        var byDay = await ReadAsync(
            factory, reader => reader.CountOrdersByDayAsync(s.TenantId, s.WarehouseId, from, to, "UTC", Ct));

        Assert.Equal(
            [
                new DayOrderCount(DateOnly.FromDateTime(first.ReleasedAt.UtcDateTime), 1),
                new DayOrderCount(DateOnly.FromDateTime(second.ReleasedAt.UtcDateTime), 1),
            ],
            byDay);
        Assert.Equal(new DiagnosisHistory(2, 1, 2, 1), history);
        Assert.Equal(2, count);
        Assert.Equal([(first.Id, true), (second.Id, false)], orders.Select(order => (order.Id, order.Urgent)));
        Assert.Equal(first.ReleasedAt, orders[0].ReleasedAt, TimeSpan.FromMilliseconds(1));
        Assert.Equal(3, lines.Count);
        var line = Assert.Single(lines, item => item.OrderId == first.Id);
        Assert.Equal(
            new SimulationLineFact(firstPick!.Lines[0].Id, first.Id, measured, s.BinA, 2m, 1.5m, 0.002m, true), line);
        var withoutProfile = Assert.Single(lines, item => item.VariantId == bare);
        Assert.Equal((null, null, false), (withoutProfile.WeightKg, withoutProfile.VolumeM3, withoutProfile.IsFragile));

        // Otro tenant no lee nada.
        var elsewhere = Guid.CreateVersion7();
        Assert.Equal(
            new DiagnosisHistory(0, 0, 0, 0),
            await ReadAsync(factory, reader => reader.ReadDiagnosisHistoryAsync(elsewhere, s.WarehouseId, from, to, Ct)));
        Assert.Equal(0, await ReadAsync(factory, reader => reader.CountOrdersAsync(elsewhere, s.WarehouseId, from, to, Ct)));
        Assert.Empty(await ReadAsync(factory, reader => reader.ListPickLinesAsync(elsewhere, [first.Id, second.Id], Ct)));
    }

    [Fact]
    public async Task OrdersAreCountedByLocalDay()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        static DateTimeOffset At(int day, int hour) => new(2026, 3, day, hour, 0, 0, TimeSpan.Zero);
        // 04:00 y 06:00 UTC del 10 son el 9 a las 23:00 y el 10 a la 01:00 en Bogotá.
        await SeedPickedOrderAsync(factory, s, At(10, 4), [new(s.VariantId, s.BinA, 1m)]);
        await SeedPickedOrderAsync(factory, s, At(10, 6), [new(s.VariantId, s.BinA, 1m)]);
        var (cancelled, _) = await SeedPickedOrderAsync(factory, s, At(10, 7), [new(s.VariantId, s.BinA, 1m)]);
        await ExecuteAsync(database, "UPDATE wms.outbound_orders SET status = 'Cancelled' WHERE id = @id", ("id", cancelled.Id));

        Task<IReadOnlyList<DayOrderCount>> Count(Guid warehouseId) => ReadAsync(
            factory, reader => reader.CountOrdersByDayAsync(s.TenantId, warehouseId, At(1, 0), At(20, 0), "America/Bogota", Ct));

        Assert.Equal(
            [new DayOrderCount(new DateOnly(2026, 3, 9), 1), new DayOrderCount(new DateOnly(2026, 3, 10), 1)],
            await Count(s.WarehouseId));
        Assert.Empty(await Count(Guid.CreateVersion7()));
    }

    [Fact]
    public async Task CancelledOrdersLinesAndTasksDoNotCount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var now = DateTimeOffset.UtcNow;
        var variants = Enumerable.Range(0, 4).Select(_ => Guid.CreateVersion7()).ToArray();
        // El que cuenta trae además una línea cancelada; el de la tarea cancelada cuenta como pedido pero sin líneas.
        var (counted, countedPick) = await SeedPickedOrderAsync(
            factory, s, now.AddDays(-5), [new(variants[0], s.BinA, 1m), new(variants[1], s.BinA, 1m)]);
        var (cancelledTask, cancelledPick) = await SeedPickedOrderAsync(factory, s, now.AddDays(-4), [new(variants[2], s.BinA, 1m)]);
        var (cancelledOrder, _) = await SeedPickedOrderAsync(factory, s, now.AddDays(-3), [new(variants[3], s.BinA, 1m)], carrier: "X");
        await ExecuteAsync(database, "UPDATE wms.task_lines SET line_status = 'Cancelled' WHERE id = @id", ("id", countedPick!.Lines[1].Id));
        await ExecuteAsync(database, "UPDATE wms.tasks SET status = 'Cancelled' WHERE id = @id", ("id", cancelledPick!.Id));
        await ExecuteAsync(database, "UPDATE wms.outbound_orders SET status = 'Cancelled' WHERE id = @id", ("id", cancelledOrder.Id));
        var (from, to) = (now.AddDays(-90), now.AddMinutes(1));

        var history = await ReadAsync(factory, reader => reader.ReadDiagnosisHistoryAsync(s.TenantId, s.WarehouseId, from, to, Ct));
        var orders = await ReadAsync(factory, reader => reader.ListOrdersAsync(s.TenantId, s.WarehouseId, from, to, Ct));
        var lines = await ReadAsync(
            factory, reader => reader.ListPickLinesAsync(s.TenantId, [counted.Id, cancelledTask.Id], Ct));

        Assert.Equal(new DiagnosisHistory(2, 0, 1, 1), history);
        Assert.Equal([counted.Id, cancelledTask.Id], orders.Select(order => order.Id));
        Assert.Equal([variants[0]], lines.Select(line => line.VariantId));
    }

    [Fact]
    public async Task ThePeakDayIsCountedInTheWarehouseZone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        static DateTimeOffset At(int day, int hour) => new(2026, 3, day, hour, 0, 0, TimeSpan.Zero);

        // En UTC el 10 tiene tres pedidos; en Bogotá dos de ellos son del 9 en la noche, que con el suyo suma tres.
        foreach (var at in new[] { At(9, 15), At(10, 3), At(10, 4), At(10, 15) })
        {
            await SeedPickedOrderAsync(factory, s, at, [new(s.VariantId, s.BinA, 1m)]);
        }

        Task<DateOnly?> Peak(string zone, int from = 1, int to = 20) => ReadAsync(
            factory, reader => reader.FindPeakDayAsync(s.TenantId, s.WarehouseId, At(from, 0), At(to, 0), zone, Ct));

        Assert.Equal(new DateOnly(2026, 3, 9), await Peak("America/Bogota"));
        Assert.Equal(new DateOnly(2026, 3, 10), await Peak("UTC"));
        // Sin pedidos no hay pico.
        Assert.Null(await Peak("America/Bogota", 15, 20));

        // Empate: gana el día más reciente.
        await SeedPickedOrderAsync(factory, s, At(12, 15), [new(s.VariantId, s.BinA, 1m)]);
        await SeedPickedOrderAsync(factory, s, At(12, 16), [new(s.VariantId, s.BinA, 1m)]);
        await SeedPickedOrderAsync(factory, s, At(12, 17), [new(s.VariantId, s.BinA, 1m)]);
        Assert.Equal(new DateOnly(2026, 3, 12), await Peak("America/Bogota"));
    }
}
