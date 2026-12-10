using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (perfil operativo) §7 y §9.2: <c>GET /operating-profile/facts</c> por HTTP, con el historial sembrado por
/// los repositorios (las salidas llegan liberadas, sin pasar por Quotations).</summary>
public sealed class OperatingProfileFactsApiTests
{
    private static OutboundOrder Released(LedgerSetup s, Guid warehouseId, DateTimeOffset at, params (Guid Variant, decimal Quantity)[] lines) =>
        OutboundOrder.Release(
            s.TenantId,
            warehouseId,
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

    private static async Task AddAsync(QepApiFactory factory, params OutboundOrder[] orders)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOutboundOrderRepository>();
        foreach (var order in orders)
        {
            repository.Add(order);
        }

        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static async Task<JsonElement> ReadFactsAsync(HttpClient client, Guid warehouseId) =>
        await JsonAsync(await client.GetAsync(FactsUrl(warehouseId), Ct), HttpStatusCode.OK);

    [Fact]
    public async Task AWarehouseWithoutHistoryAnswersNullsWithSampleZero()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var client = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var facts = await ReadFactsAsync(client, warehouse.Id);

        Assert.Equal(90, facts.GetProperty("windowDays").GetInt32());
        Assert.Equal(TimeSpan.FromDays(90), facts.GetProperty("to").GetDateTimeOffset() - facts.GetProperty("from").GetDateTimeOffset());
        foreach (var name in new[] { "ordersPerDay", "linesPerOrder", "unitsPerLine", "urgentPercent", "productsByClass" })
        {
            var fact = facts.GetProperty(name);
            Assert.Equal(JsonValueKind.Null, fact.GetProperty("value").ValueKind);
            Assert.Equal(0, fact.GetProperty("sampleSize").GetInt32());
        }

        Assert.Equal("OutboundOrders", facts.GetProperty("ordersPerDay").GetProperty("source").GetString());
        Assert.Equal("PickTasks", facts.GetProperty("urgentPercent").GetProperty("source").GetString());
    }

    [Fact]
    public async Task FactsComeFromTheReleasedNotCancelledOrdersOfTheWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var client = CreateIntelligenceReader(factory);
        var now = DateTimeOffset.UtcNow;
        var (v1, v2) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        // La primera salió hace 10 días y medio: 11 días desde el primer pedido (el cálculo redondea hacia arriba).
        await AddAsync(
            factory,
            Released(s, s.WarehouseId, now.AddHours(-(10 * 24 + 12)), (v1, 2m), (v2, 3m)),
            Released(s, s.WarehouseId, now.AddDays(-2), (v1, 5m)));

        var facts = await ReadFactsAsync(client, s.WarehouseId);

        var ordersPerDay = facts.GetProperty("ordersPerDay");
        Assert.Equal(0.18m, ordersPerDay.GetProperty("value").GetDecimal());
        Assert.Equal(2, ordersPerDay.GetProperty("sampleSize").GetInt32());
        Assert.Equal(1.5m, facts.GetProperty("linesPerOrder").GetProperty("value").GetDecimal());
        var unitsPerLine = facts.GetProperty("unitsPerLine");
        Assert.Equal(3.33m, unitsPerLine.GetProperty("value").GetDecimal());
        Assert.Equal(3, unitsPerLine.GetProperty("sampleSize").GetInt32());
        Assert.Equal(0m, facts.GetProperty("urgentPercent").GetProperty("value").GetDecimal());
    }

    [Fact]
    public async Task CancelledOrdersAndLinesOlderOrdersAndOtherWarehousesDoNotCount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var client = CreateIntelligenceReader(factory);
        var other = await CreateWarehouseAsync(s.Manager, "MDE");
        var now = DateTimeOffset.UtcNow;
        var (v1, v2) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var counted = Released(s, s.WarehouseId, now.AddDays(-5), (v1, 4m));
        var withCancelledLine = Released(s, s.WarehouseId, now.AddDays(-3), (v1, 6m), (v2, 100m));
        var cancelled = Released(s, s.WarehouseId, now.AddDays(-1), (v1, 7m));
        cancelled.Cancel("prueba", now);
        await AddAsync(
            factory,
            counted,
            withCancelledLine,
            cancelled,
            Released(s, s.WarehouseId, now.AddDays(-100), (v1, 11m)),
            Released(s, other.Id, now.AddDays(-2), (v1, 13m)));
        await ExecuteAsync(
            database,
            "UPDATE wms.outbound_order_lines SET line_status = 'Cancelled' WHERE outbound_order_id = @o AND variant_id = @v",
            ("o", withCancelledLine.Id),
            ("v", v2));

        var facts = await ReadFactsAsync(client, s.WarehouseId);

        // Dos pedidos (la cancelada, la de hace 100 días y la de otra bodega no cuentan) y dos líneas (la cancelada tampoco): 10 unidades.
        Assert.Equal(2, facts.GetProperty("ordersPerDay").GetProperty("sampleSize").GetInt32());
        Assert.Equal(1m, facts.GetProperty("linesPerOrder").GetProperty("value").GetDecimal());
        var unitsPerLine = facts.GetProperty("unitsPerLine");
        Assert.Equal(5m, unitsPerLine.GetProperty("value").GetDecimal());
        Assert.Equal(2, unitsPerLine.GetProperty("sampleSize").GetInt32());
    }

    [Fact]
    public async Task AnOrderWhosePickIsUrgentCountsAsUrgent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var client = CreateIntelligenceReader(factory);
        var now = DateTimeOffset.UtcNow;
        var urgent = Released(s, s.WarehouseId, now.AddDays(-4), (s.VariantId, 2m));
        var calm = Released(s, s.WarehouseId, now.AddDays(-3), (s.VariantId, 2m));
        await AddAsync(factory, urgent, calm);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var pick = WarehouseTask.CreatePick(
                s.TenantId,
                $"T-{Guid.NewGuid():N}"[..32],
                new WarehouseId(s.WarehouseId),
                new OwnerId(s.OwnerId),
                [WarehouseTaskLine.CreatePick(s.VariantId, null, new LocationId(s.BinA), 2m, null)],
                urgent.Id,
                null,
                now);
            pick.ChangePriority(5, true, Guid.CreateVersion7(), now);
            scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().Add(pick);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        var facts = await ReadFactsAsync(client, s.WarehouseId);

        var percent = facts.GetProperty("urgentPercent");
        Assert.Equal(50m, percent.GetProperty("value").GetDecimal());
        Assert.Equal(2, percent.GetProperty("sampleSize").GetInt32());
        Assert.Equal("PickTasks", percent.GetProperty("source").GetString());
    }

    [Fact]
    public async Task ProductsAreClassifiedAbcByLines()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var client = CreateIntelligenceReader(factory);
        var now = DateTimeOffset.UtcNow;
        Guid[] variants = [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()];
        // 20 líneas: v1 con 16 (80 % acumulado antes de la segunda), v2 con 2, v3 con 1 y v4 con 1.
        var orders = Enumerable.Range(0, 16)
            .Select(index =>
            {
                List<(Guid, decimal)> lines = [(variants[0], 1m)];
                if (index < 2)
                {
                    lines.Add((variants[1], 1m));
                }

                if (index == 0)
                {
                    lines.Add((variants[2], 1m));
                    lines.Add((variants[3], 1m));
                }

                return Released(s, s.WarehouseId, now.AddDays(-1 - index), [.. lines]);
            })
            .ToArray();
        await AddAsync(factory, orders);

        var facts = await ReadFactsAsync(client, s.WarehouseId);

        var classes = facts.GetProperty("productsByClass");
        Assert.Equal(4, classes.GetProperty("sampleSize").GetInt32());
        var value = classes.GetProperty("value");
        Assert.Equal((1, 2, 1), (value.GetProperty("a").GetInt32(), value.GetProperty("b").GetInt32(), value.GetProperty("c").GetInt32()));
    }
}
