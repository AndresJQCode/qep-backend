using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Messaging;
using Modules.Wms.Infrastructure.Persistence;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec inventario básico, de punta a punta: cada módulo publica al outbox como lo haría y el procesador real aplica contra
/// las reservas de demanda y el ledger. Los eventos se escriben con el contrato de §5.1.</summary>
public sealed class BasicInventoryEndToEndTests
{
    private static readonly Guid Tenant = Guid.Parse(WmsApiHarness.TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record OrderLine(Guid LineId, Guid? VariantId, decimal Quantity, string Kind = "Physical");

    private sealed class World(PooledLease lease)
    {
        public PooledLease Lease { get; } = lease;

        private int _tick;

        public TestDatabase Database { get; } = lease.Database;

        public QepApiFactory Factory { get; } = lease.Factory;

        public WmsInventoryEventsProcessor Processor { get; } = lease.Factory.Services.GetRequiredService<WmsInventoryEventsProcessor>();

        public DateTimeOffset NextAt() => DateTimeOffset.UtcNow.AddHours(-1).AddSeconds(++_tick);
    }

    private static async Task<World> OpenWorldAsync(IEnumerable<TenantModuleKey>? modules = null)
    {
        var lease = await RentAsync(modules);
        return await DisposeOnFailureAsync(lease.DisposeAsync, async () =>
        {
            await SeedCallerMembershipAsync(lease.Factory);
            return new World(lease);
        });
    }

    private static async Task DisposeAsync(World world) => await world.Lease.DisposeAsync();

    private static async Task<Guid> VariantAsync(World world, string code) =>
        await CreateVariantAsync(world.Factory, code, null, [12], name: "Producto " + code);

    private static OrderLine Line(Guid variant, decimal quantity) => new(Guid.CreateVersion7(), variant, quantity);

    private static object[] Lines(IEnumerable<OrderLine> lines) =>
        [.. lines.Select(line => new { lineId = line.LineId, variantId = line.VariantId, quantity = line.Quantity, productKind = line.Kind })];

    private static async Task<OutboxRow> PublishAsync(World world, string eventName, Guid documentId, string idName, long version, Dictionary<string, object?> extra)
    {
        var at = world.NextAt();
        var payload = new Dictionary<string, object?>
        {
            ["tenantId"] = Tenant,
            [idName] = documentId,
            ["version"] = version,
            ["occurredAt"] = at,
        };
        foreach (var (key, value) in extra)
        {
            payload[key] = value;
        }

        var id = Guid.CreateVersion7();
        var json = JsonSerializer.Serialize(payload);
        var correlation = documentId.ToString("D", CultureInfo.InvariantCulture);
        await ExecuteAsync(
            world.Database,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES (@id, @event, @payload::jsonb, @correlation, @occurredAt, 0)
            """,
            ("id", id),
            ("event", eventName),
            ("payload", json),
            ("correlation", correlation),
            ("occurredAt", at));
        return new OutboxRow(id, eventName, json, correlation, at);
    }

    private static Task<OutboxRow> OrderEventAsync(
        World world,
        string suffix,
        Guid orderId,
        long version,
        IEnumerable<OrderLine>? lines = null,
        bool? isPrepared = null,
        bool? fromPlatform = null,
        string? origin = null,
        bool awaiting = false)
    {
        var extra = new Dictionary<string, object?>();
        if (lines is not null)
        {
            extra["lines"] = Lines(lines);
        }

        if (isPrepared is not null)
        {
            extra["isPrepared"] = isPrepared;
        }

        if (fromPlatform is not null)
        {
            extra["fromPlatform"] = fromPlatform;
        }

        if (origin is not null)
        {
            extra["origin"] = origin;
        }

        if (suffix == "created")
        {
            extra["awaitingWholesaleApproval"] = awaiting;
        }

        return PublishAsync(world, $"quotations.order.{suffix}.v1", orderId, "orderId", version, extra);
    }

    private static Task<OutboxRow> PurchaseReceivedAsync(World world, Guid orderId, IEnumerable<OrderLine> lines, string origin = "Manual") =>
        PublishAsync(
            world,
            "purchases.order.received.v1",
            orderId,
            "purchaseOrderId",
            2,
            new Dictionary<string, object?> { ["origin"] = origin, ["lines"] = Lines(lines) });

    private static Task<OutboxRow> PosCreatedAsync(World world, Guid saleId, IEnumerable<OrderLine> lines) =>
        PublishAsync(world, "pos.sale.created.v1", saleId, "saleId", 1, new Dictionary<string, object?> { ["lines"] = Lines(lines) });

    private static Task<OutboxRow> PosVoidedAsync(World world, Guid saleId) =>
        PublishAsync(world, "pos.sale.voided.v1", saleId, "saleId", 2, []);

    private static async Task DrainAsync(World world)
    {
        for (var pass = 0; pass < 20 && await world.Processor.ProcessBatchAsync(Ct); pass++)
        {
        }
    }

    private static Task<string> StateAsync(World world, string type, Guid id) =>
        ScalarAsync<string>(
            world.Database,
            "SELECT status FROM wms.document_stock_states WHERE tenant_id = @t AND document_type = @type AND document_id = @id",
            ("t", Tenant),
            ("type", type),
            ("id", id));

    private static Task<decimal> OnHandAsync(World world, Guid variant) =>
        ScalarAsync<decimal>(
            world.Database,
            """
            SELECT coalesce(sum(b.on_hand), 0) FROM wms.stock_balances b
            JOIN wms.warehouses w ON w.general_location_id = b.location_id
            WHERE b.tenant_id = @t AND b.variant_id = @v AND b.status = 'Available'
            """,
            ("t", Tenant),
            ("v", variant));

    private static Task<string> ReservationsAsync(World world, Guid orderId) =>
        ScalarAsync<string>(
            world.Database,
            """
            SELECT coalesce(string_agg(status || ':' || trim_scale(quantity)::text, ',' ORDER BY created_at, id), '')
            FROM wms.reservations WHERE tenant_id = @t AND demand_id = @d
            """,
            ("t", Tenant),
            ("d", orderId));

    private static Task<long> MovementsAsync(World world, string reason, string? documentType = null) =>
        ScalarAsync<long>(
            world.Database,
            "SELECT count(*) FROM wms.stock_movements WHERE tenant_id = @t AND reason = @r AND (@type::text IS NULL OR document_type = @type)",
            ("t", Tenant),
            ("r", reason),
            ("type", documentType));

    private static Task<long> PrincipalCountAsync(World world) =>
        ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.warehouses WHERE tenant_id = @t AND is_principal", ("t", Tenant));

    private static async Task<Guid> GeneralLocationAsync(World world) =>
        await ScalarAsync<Guid>(
            world.Database, "SELECT general_location_id FROM wms.warehouses WHERE tenant_id = @t AND is_principal", ("t", Tenant));

    [Fact]
    public async Task AReceivedPurchaseAddsToGeneral()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "REC1");
            var order = Guid.CreateVersion7();
            await PurchaseReceivedAsync(world, order, [Line(variant, 5)]);

            await DrainAsync(world);

            Assert.Equal(5m, await OnHandAsync(world, variant));
            Assert.Equal("Received", await StateAsync(world, "PurchaseOrder", order));
            Assert.Equal(1L, await PrincipalCountAsync(world));
            Assert.Equal(1L, await MovementsAsync(world, "Receipt", "PurchaseOrder"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AManualOriginReceiptIsSkippedWhenTheOrderHasAWmsReceipt()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "REC2");
            var order = Guid.CreateVersion7();
            await ExecuteAsync(
                world.Database,
                """
                INSERT INTO wms.document_stock_states (tenant_id, document_type, document_id, last_version, status, skipped_line_ids, updated_at)
                VALUES (@t, 'PurchaseOrder', @d, 1, 'ReceivedByWms', '[]'::jsonb, now())
                """,
                ("t", Tenant),
                ("d", order));
            await PurchaseReceivedAsync(world, order, [Line(variant, 5)]);

            await DrainAsync(world);

            Assert.Equal(0m, await OnHandAsync(world, variant));
            Assert.Equal("ReceivedByWms", await StateAsync(world, "PurchaseOrder", order));
            Assert.Equal(0L, await MovementsAsync(world, "Receipt"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    // Spec T3a 5.6.2 y 12 B4: sólo un ReceivedByWms aparta el recibo manual. Un documento de entrada abierto, sin ninguna recepción
    // confirmada (no hay fila de estado), no lo aparta: el recibo manual todavía suma. Caracteriza lo que ya hace
    // DocumentStockMachine; la otra mitad la fija AManualOriginReceiptIsSkippedWhenTheOrderHasAWmsReceipt.
    [Fact]
    public async Task AManualReceiptWithAnOpenUnconfirmedInboundDocumentStillAdds()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "REC3");
            var order = Guid.CreateVersion7();
            await using (var scope = world.Factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IWmsProvisioner>().EnsureAsync(Tenant, Ct);
            }

            await ExecuteAsync(
                world.Database,
                """
                INSERT INTO wms.inbound_documents
                    (id, tenant_id, owner_id, warehouse_id, source_type, source_id, source_number, supplier_name, status, opened_by, opened_at, version)
                SELECT @id, w.tenant_id, o.id, w.id, 'PurchaseOrder', @order, 'OC-0003', 'Proveedor SA', 'Open', @by, now(), 1
                FROM wms.warehouses w JOIN wms.owners o ON o.tenant_id = w.tenant_id
                WHERE w.tenant_id = @t AND w.is_principal
                LIMIT 1
                """,
                ("id", Guid.CreateVersion7()),
                ("order", order),
                ("by", Guid.CreateVersion7()),
                ("t", Tenant));
            await PurchaseReceivedAsync(world, order, [Line(variant, 4)]);

            await DrainAsync(world);

            Assert.Equal(4m, await OnHandAsync(world, variant));
            Assert.Equal("Received", await StateAsync(world, "PurchaseOrder", order));
            Assert.Equal(1L, await MovementsAsync(world, "Receipt", "PurchaseOrder"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ACreatedOrderReservesAndPreparedTakesOut()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "ORD1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 3) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await DrainAsync(world);

            Assert.Equal("Reserved", await StateAsync(world, "Order", order));
            Assert.Equal("Open:3", await ReservationsAsync(world, order));
            Assert.Equal(10m, await OnHandAsync(world, variant));

            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await DrainAsync(world);

            Assert.Equal("TakenOutByPrepare", await StateAsync(world, "Order", order));
            Assert.Equal("Consumed:3", await ReservationsAsync(world, order));
            Assert.Equal(7m, await OnHandAsync(world, variant));
            Assert.Equal(1L, await MovementsAsync(world, "Ship", "Order"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task EditingReplacesTheReservation()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "EDT1");
            var order = Guid.CreateVersion7();
            var line = Line(variant, 3);
            await OrderEventAsync(world, "created", order, 1, [line]);
            await OrderEventAsync(world, "edited", order, 2, [line with { Quantity = 5 }]);

            await DrainAsync(world);

            Assert.Equal("Released:3,Open:5", await ReservationsAsync(world, order));
            Assert.Equal("Reserved", await StateAsync(world, "Order", order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task UnpreparingCompensatesExactlyThePostedBatchAndReservesAgain()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "UNP1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 3) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await OrderEventAsync(world, "unprepared", order, 3);

            await DrainAsync(world);

            Assert.Equal(10m, await OnHandAsync(world, variant));
            Assert.Equal("Reserved", await StateAsync(world, "Order", order));
            Assert.Equal("Consumed:3,Open:3", await ReservationsAsync(world, order));
            Assert.Equal(1L, await MovementsAsync(world, "Reversal", "Order"));
            Assert.Equal(
                1L,
                await ScalarAsync<long>(
                    world.Database,
                    "SELECT count(DISTINCT batch_id) FROM wms.stock_movements WHERE tenant_id = @t AND document_type = 'Order' AND document_id = @d",
                    ("t", Tenant),
                    ("d", order)));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ArchivingUnpreparedTakesOutAndUnarchivingReturns()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "ARC1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 4) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await OrderEventAsync(world, "archived", order, 2, lines, isPrepared: false);
            await DrainAsync(world);

            Assert.Equal("TakenOutByArchive", await StateAsync(world, "Order", order));
            Assert.Equal(6m, await OnHandAsync(world, variant));

            await OrderEventAsync(world, "unarchived", order, 3, isPrepared: false);
            await DrainAsync(world);

            Assert.Equal("Reserved", await StateAsync(world, "Order", order));
            Assert.Equal(10m, await OnHandAsync(world, variant));
            Assert.Equal("Consumed:4,Open:4", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task APlatformCancelOfAPreparedOrderReturnsNothing()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "PLT1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var order = Guid.CreateVersion7();
            var line = Line(variant, 3);
            await OrderEventAsync(world, "created", order, 1, [line]);
            await OrderEventAsync(world, "prepared", order, 2, [line], origin: "Manual");
            await OrderEventAsync(world, "edited", order, 3, [line with { Quantity = 6 }]);
            await OrderEventAsync(world, "cancelled", order, 4, fromPlatform: true);

            await DrainAsync(world);

            Assert.Equal("Released", await StateAsync(world, "Order", order));
            Assert.Equal(7m, await OnHandAsync(world, variant));
            Assert.Equal(0L, await MovementsAsync(world, "Reversal"));
            Assert.Equal("Consumed:3", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AConsoleCancelReleases()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "CAN1");
            var order = Guid.CreateVersion7();
            await OrderEventAsync(world, "created", order, 1, [Line(variant, 3)]);
            await OrderEventAsync(world, "cancelled", order, 2, fromPlatform: false);

            await DrainAsync(world);

            Assert.Equal("Released", await StateAsync(world, "Order", order));
            Assert.Equal("Released:3", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    // Tarjeta 606 (DP-2): una reserva abierta sola no bloquea la eliminación del pedido.
    [Fact]
    public async Task AReservedOrderDoesNotBlockItsDeletion()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DEL1");
            var order = Guid.CreateVersion7();
            await OrderEventAsync(world, "created", order, 1, [Line(variant, 3)]);
            await DrainAsync(world);
            Assert.Equal("Reserved", await StateAsync(world, "Order", order));

            await using var scope = world.Factory.Services.CreateAsyncScope();
            var blockers = scope.ServiceProvider.GetRequiredService<IOrderDeletionBlockers>();

            Assert.False(await blockers.AnyAsync(Tenant, order, Ct));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    // Tarjeta 606: el pedido eliminado suelta lo que tenía apartado, como una anulación.
    [Fact]
    public async Task ADeletedOrderReleasesItsReservation()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DEL2");
            var order = Guid.CreateVersion7();
            await OrderEventAsync(world, "created", order, 1, [Line(variant, 3)]);
            await OrderEventAsync(world, "deleted", order, 2);

            await DrainAsync(world);

            Assert.Equal("Released", await StateAsync(world, "Order", order));
            Assert.Equal("Released:3", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    // Tarjeta 606: eliminado antes de que el WMS alcance a reservar; el created atrasado trae una versión menor y no aparta nada.
    [Fact]
    public async Task ADeletionDeliveredBeforeItsCreatedLeavesNothingReserved()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DEL3");
            var order = Guid.CreateVersion7();
            await InsertRawAsync(world, "quotations.order.deleted.v1", order, "orderId", 2, world.NextAt(), []);
            await DrainAsync(world);
            Assert.Equal("None", await StateAsync(world, "Order", order));

            await InsertRawAsync(
                world,
                "quotations.order.created.v1",
                order,
                "orderId",
                1,
                world.NextAt(),
                new Dictionary<string, object?> { ["awaitingWholesaleApproval"] = false, ["lines"] = Lines([Line(variant, 3)]) });
            await DrainAsync(world);

            Assert.Equal("None", await StateAsync(world, "Order", order));
            Assert.Equal(string.Empty, await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task APosSaleTakesOutAndVoidReturns()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "POS1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var sale = Guid.CreateVersion7();
            await PosCreatedAsync(world, sale, [Line(variant, 4)]);
            await DrainAsync(world);

            Assert.Equal(6m, await OnHandAsync(world, variant));
            Assert.Equal("Shipped", await StateAsync(world, "PosSale", sale));

            await PosVoidedAsync(world, sale);
            await DrainAsync(world);

            Assert.Equal(10m, await OnHandAsync(world, variant));
            Assert.Equal("Voided", await StateAsync(world, "PosSale", sale));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ASaleOfANeverReceivedVariantGoesNegative()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "NEG1");
            await PosCreatedAsync(world, Guid.CreateVersion7(), [Line(variant, 3)]);

            await DrainAsync(world);

            Assert.Equal(-3m, await OnHandAsync(world, variant));

            // Un Move desde ese saldo negativo sigue frenado.
            var general = await GeneralLocationAsync(world);
            var receiving = await ScalarAsync<Guid>(
                world.Database,
                "SELECT l.id FROM wms.locations l JOIN wms.warehouses w ON w.id = l.warehouse_id WHERE w.is_principal AND l.code = 'REC-01' AND w.tenant_id = @t",
                ("t", Tenant));
            var owner = await ScalarAsync<Guid>(world.Database, "SELECT id FROM wms.owners WHERE tenant_id = @t AND kind = 'Self'", ("t", Tenant));
            var move = new LedgerEntry(
                new StockKey(owner, general, variant, null, StockStatus.Available),
                new StockKey(owner, receiving, variant, null, StockStatus.Available),
                1,
                null,
                MovementReason.InternalMove,
                null,
                DateTimeOffset.UtcNow);
            var batch = new LedgerBatch(
                Tenant, Guid.CreateVersion7(), Guid.NewGuid().ToString(), new LedgerActor(Guid.Parse(SubjectId), LedgerActorType.Human, null), [move]);

            var error = await Assert.ThrowsAsync<StockInsufficientException>(() => PostAsync(world.Factory, batch));

            Assert.Equal("wms.stock.insufficient", error.Code);
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AServiceLineMovesNothing()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "SRV1");
            var order = Guid.CreateVersion7();
            var service = new OrderLine(Guid.CreateVersion7(), variant, 2, "Service");
            await OrderEventAsync(world, "created", order, 1, [service]);
            await OrderEventAsync(world, "prepared", order, 2, [service], origin: "Manual");

            await DrainAsync(world);

            Assert.Equal(string.Empty, await ReservationsAsync(world, order));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.stock_movements"));
            Assert.Equal("TakenOutByPrepare", await StateAsync(world, "Order", order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AnUntrackedProductMovesNothingInPurchasesOrdersOrPos()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await CreateVariantAsync(world.Factory, "NOINV1", null, [12], name: "Producto NOINV1", tracksInventory: false);
            var purchase = Guid.CreateVersion7();
            await PurchaseReceivedAsync(world, purchase, [Line(variant, 5)]);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 2) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            var sale = Guid.CreateVersion7();
            await PosCreatedAsync(world, sale, [Line(variant, 1)]);

            await DrainAsync(world);

            Assert.Equal(0m, await OnHandAsync(world, variant));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.stock_movements"));
            Assert.Equal(string.Empty, await ReservationsAsync(world, order));
            Assert.Equal("Received", await StateAsync(world, "PurchaseOrder", purchase));
            Assert.Equal("TakenOutByPrepare", await StateAsync(world, "Order", order));
            Assert.Equal("Shipped", await StateAsync(world, "PosSale", sale));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task TurningTrackingOffKeepsTheBalanceAndAVoidStillReturns()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "NOINV2");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var sale = Guid.CreateVersion7();
            await PosCreatedAsync(world, sale, [Line(variant, 4)]);
            await DrainAsync(world);
            Assert.Equal(6m, await OnHandAsync(world, variant));

            await SetTracksInventoryAsync(world.Factory, variant, false);
            Assert.Equal(6m, await OnHandAsync(world, variant));

            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 5)]);
            await DrainAsync(world);
            Assert.Equal(6m, await OnHandAsync(world, variant));

            await PosVoidedAsync(world, sale);
            await DrainAsync(world);
            Assert.Equal(10m, await OnHandAsync(world, variant));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AReservationMadeBeforeTurningTrackingOffIsStillTakenOut()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "NOINV3");
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 2) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await DrainAsync(world);
            Assert.Equal("Open:2", await ReservationsAsync(world, order));

            await SetTracksInventoryAsync(world.Factory, variant, false);
            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await DrainAsync(world);

            Assert.Equal(-2m, await OnHandAsync(world, variant));
            Assert.Equal("Consumed:2", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ALotTrackedVariantIsSkippedAndTheRestPosts()
    {
        var world = await OpenWorldAsync();
        try
        {
            var tracked = await VariantAsync(world, "LOT1");
            var plain = await VariantAsync(world, "LOT2");
            await SetTrackingAsync(CreateManager(world.Factory), tracked, "Lot");
            var order = Guid.CreateVersion7();
            var trackedLine = Line(tracked, 2);
            await PurchaseReceivedAsync(world, order, [trackedLine, Line(plain, 4)]);

            await DrainAsync(world);

            Assert.Equal(4m, await OnHandAsync(world, plain));
            Assert.Equal(0m, await OnHandAsync(world, tracked));
            Assert.Equal(
                1L,
                await ScalarAsync<long>(
                    world.Database,
                    "SELECT count(*) FROM wms.document_stock_states WHERE document_id = @d AND skipped_line_ids @> @ids::jsonb",
                    ("d", order),
                    ("ids", JsonSerializer.Serialize(new[] { trackedLine.LineId }))));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AnUnknownVariantIsSkippedNotRetried()
    {
        var world = await OpenWorldAsync();
        try
        {
            var order = Guid.CreateVersion7();
            await PurchaseReceivedAsync(world, order, [Line(Guid.CreateVersion7(), 2)]);

            await DrainAsync(world);

            Assert.Equal("Received", await StateAsync(world, "PurchaseOrder", order));
            Assert.Equal(
                1L,
                await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.inbox_messages WHERE processed_at IS NOT NULL"));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.stock_movements"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ATenantWithoutTheModuleCreatesNothing()
    {
        var world = await OpenWorldAsync(TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Wms));
        try
        {
            var variant = await VariantAsync(world, "OFF1");
            var order = Guid.CreateVersion7();
            await OrderEventAsync(world, "created", order, 1, [Line(variant, 3)]);
            await PosCreatedAsync(world, Guid.CreateVersion7(), [Line(variant, 1)]);

            await DrainAsync(world);

            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.document_stock_states"));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.warehouses"));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.reservations"));
            Assert.Equal(
                2L,
                await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.inbox_messages WHERE processed_at IS NOT NULL"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task EventsOfADocumentWithStateApplyWithTheModuleOff()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "OFF2");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 3) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await DrainAsync(world);
            await ExecuteAsync(
                world.Database, "DELETE FROM tenancy.tenant_modules WHERE tenant_id = @t AND module_key = 'wms'", ("t", Tenant));

            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await DrainAsync(world);

            Assert.Equal("TakenOutByPrepare", await StateAsync(world, "Order", order));
            Assert.Equal(7m, await OnHandAsync(world, variant));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task TwoConcurrentFirstEventsProvisionOnePrincipal()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "CON1");
            var first = Guid.CreateVersion7();
            var second = Guid.CreateVersion7();
            var messages = new[]
            {
                Message(world, "pos.sale.created.v1", "saleId", first, variant),
                Message(world, "pos.sale.created.v1", "saleId", second, variant),
            };

            await Task.WhenAll(messages.Select(message => ApplyDirectlyAsync(world, message)));

            Assert.Equal(1L, await PrincipalCountAsync(world));
            Assert.Equal(1L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.warehouses WHERE tenant_id = @t", ("t", Tenant)));
            Assert.Equal("Shipped", await StateAsync(world, "PosSale", first));
            Assert.Equal("Shipped", await StateAsync(world, "PosSale", second));
            Assert.Equal(-2m, await OnHandAsync(world, variant));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task TheOldestActiveWarehouseBecomesPrincipal()
    {
        var world = await OpenWorldAsync();
        try
        {
            var manager = CreateManager(world.Factory);
            var older = await CreateWarehouseAsync(manager, "AAA");
            await Task.Delay(50, Ct);
            var newer = await CreateWarehouseAsync(manager, "BBB");
            var variant = await VariantAsync(world, "OLD1");

            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 2)]);
            await DrainAsync(world);

            Assert.Equal(
                older.Id,
                await ScalarAsync<Guid>(world.Database, "SELECT id FROM wms.warehouses WHERE tenant_id = @t AND is_principal", ("t", Tenant)));
            Assert.Equal(
                0L,
                await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.warehouses WHERE id = @id AND is_principal", ("id", newer.Id)));
            Assert.Equal(2m, await OnHandAsync(world, variant));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ACountOnGeneralParksTheSaleUntilItCloses()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "CNT1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            await DrainAsync(world);
            var general = await GeneralLocationAsync(world);
            await ExecuteAsync(world.Database, "UPDATE wms.locations SET status = 'Counting' WHERE id = @id", ("id", general));
            var sale = Guid.CreateVersion7();
            await PosCreatedAsync(world, sale, [Line(variant, 3)]);

            await DrainAsync(world);

            Assert.Equal(10m, await OnHandAsync(world, variant));
            Assert.Equal(
                0L,
                await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.inbox_messages WHERE processed_at IS NULL") - 1L);

            await ExecuteAsync(world.Database, "UPDATE wms.locations SET status = 'Active' WHERE id = @id", ("id", general));
            await ExecuteAsync(world.Database, "UPDATE wms.inbox_messages SET claimed_until = now() - interval '1 second' WHERE processed_at IS NULL");
            await DrainAsync(world);

            Assert.Equal(7m, await OnHandAsync(world, variant));
            Assert.Equal("Shipped", await StateAsync(world, "PosSale", sale));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AReversalAfterAChangeOfPrincipalGoesToTheOriginalWarehouse()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "CHG1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 3) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await DrainAsync(world);
            var original = await ScalarAsync<Guid>(
                world.Database, "SELECT id FROM wms.warehouses WHERE tenant_id = @t AND is_principal", ("t", Tenant));

            var manager = CreateManager(world.Factory);
            var other = await CreateWarehouseAsync(manager, "OTR");
            var version = await ScalarAsync<long>(world.Database, "SELECT version FROM wms.warehouses WHERE id = @id", ("id", other.Id));
            using var put = new HttpRequestMessage(HttpMethod.Put, $"{WmsUrl()}/warehouses/{other.Id}/principal")
            {
                Content = JsonContent.Create(new { version }),
            };
            put.Headers.Add("X-Qep-Client", "web");
            (await manager.SendAsync(put, Ct)).EnsureSuccessStatusCode();

            await OrderEventAsync(world, "unprepared", order, 3);
            await DrainAsync(world);

            Assert.Equal(
                10m,
                await ScalarAsync<decimal>(
                    world.Database,
                    "SELECT coalesce(sum(b.on_hand), 0) FROM wms.stock_balances b WHERE b.warehouse_id = @w AND b.variant_id = @v AND b.status = 'Available' AND b.location_id = (SELECT general_location_id FROM wms.warehouses WHERE id = @w)",
                    ("w", original),
                    ("v", variant)));
            Assert.Equal(
                0L,
                await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.stock_balances WHERE warehouse_id = @w AND variant_id = @v", ("w", other.Id), ("v", variant)));
            Assert.Equal(
                original,
                await ScalarAsync<Guid>(
                    world.Database, "SELECT warehouse_id FROM wms.reservations WHERE demand_id = @d AND status = 'Open'", ("d", order)));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AMessageReclaimedAfterItsLeaseExpiredIsCountedOnce()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "LEA1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            await DrainAsync(world);
            var sale = Guid.CreateVersion7();
            var row = await PosCreatedAsync(world, sale, [Line(variant, 4)]);

            // La réplica A reclama y se demora; el reclamo vence y la B reclama el mismo mensaje.
            await using var scopeA = world.Factory.Services.CreateAsyncScope();
            await using var scopeB = world.Factory.Services.CreateAsyncScope();
            var dbA = scopeA.ServiceProvider.GetRequiredService<WmsDbContext>();
            var dbB = scopeB.ServiceProvider.GetRequiredService<WmsDbContext>();
            var now = DateTimeOffset.UtcNow;
            var attemptsA = await InboxClaims.TryClaimAsync<WmsInboxMessage>(dbA, WmsInventoryEventsProcessor.Consumer, row.Id, now, [ClaimedOutboxConsumer.ClaimLease], Ct);
            await ExecuteAsync(world.Database, "UPDATE wms.inbox_messages SET claimed_until = now() - interval '1 second' WHERE processed_at IS NULL");
            var attemptsB = await InboxClaims.TryClaimAsync<WmsInboxMessage>(dbB, WmsInventoryEventsProcessor.Consumer, row.Id, now, [ClaimedOutboxConsumer.ClaimLease], Ct);
            Assert.Equal(1, attemptsA);
            Assert.Equal(2, attemptsB);

            var results = await Task.WhenAll(
                SettleAsync(world.Processor.ProcessAsync(new ClaimedMessage(scopeA.ServiceProvider, dbA, row, now, attemptsA!.Value), Ct)),
                SettleAsync(world.Processor.ProcessAsync(new ClaimedMessage(scopeB.ServiceProvider, dbB, row, now, attemptsB!.Value), Ct)));

            Assert.Equal(1, results.Count(succeeded => succeeded));
            Assert.Equal(6m, await OnHandAsync(world, variant));
            Assert.Equal(1L, await MovementsAsync(world, "Ship", "PosSale"));
            Assert.Equal(
                1L,
                await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.inbox_messages WHERE message_id = @id AND processed_at IS NOT NULL", ("id", row.Id)));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    private static async Task<bool> SettleAsync(Task work)
    {
        try
        {
            await work;
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }

    [Fact]
    public async Task ACancelDeliveredBeforeItsCreatedLeavesNothingReserved()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "LATE1");
            var order = Guid.CreateVersion7();
            // El cancelado (v2) llega primero: se inserta con una fecha anterior a la del creado, y el orden por versión no lo frena
            // porque el creado todavía no existe en el outbox.
            await InsertRawAsync(world, "quotations.order.cancelled.v1", order, "orderId", 2, world.NextAt(), new Dictionary<string, object?> { ["fromPlatform"] = false });
            await DrainAsync(world);
            Assert.Equal("None", await StateAsync(world, "Order", order));

            await InsertRawAsync(
                world,
                "quotations.order.created.v1",
                order,
                "orderId",
                1,
                world.NextAt(),
                new Dictionary<string, object?> { ["awaitingWholesaleApproval"] = false, ["lines"] = Lines([Line(variant, 3)]) });
            await DrainAsync(world);

            Assert.Equal("None", await StateAsync(world, "Order", order));
            Assert.Equal(string.Empty, await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task PrepareArchiveUnarchiveMovesNothingMoreThanThePrepare()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "PAU1");
            await PurchaseReceivedAsync(world, Guid.CreateVersion7(), [Line(variant, 10)]);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 3) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await OrderEventAsync(world, "archived", order, 3, lines, isPrepared: true);
            await OrderEventAsync(world, "unarchived", order, 4, isPrepared: true);

            await DrainAsync(world);

            Assert.Equal("TakenOutByPrepare", await StateAsync(world, "Order", order));
            Assert.Equal(7m, await OnHandAsync(world, variant));
            Assert.Equal(1L, await MovementsAsync(world, "Ship", "Order"));
            Assert.Equal(0L, await MovementsAsync(world, "Reversal"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AQuantityWithMoreDecimalsThanTheProfileAdmitsIsSkippedAndTheRestPosts()
    {
        var world = await OpenWorldAsync();
        try
        {
            var fractional = await VariantAsync(world, "PRC1");
            var whole = await VariantAsync(world, "PRC2");
            var order = Guid.CreateVersion7();
            var fractionalLine = Line(fractional, 1.5m);
            await PurchaseReceivedAsync(world, order, [fractionalLine, Line(whole, 4)]);

            await DrainAsync(world);

            Assert.Equal(4m, await OnHandAsync(world, whole));
            Assert.Equal(0m, await OnHandAsync(world, fractional));
            Assert.Equal(
                1L,
                await ScalarAsync<long>(
                    world.Database,
                    "SELECT count(*) FROM wms.document_stock_states WHERE document_id = @d AND skipped_line_ids @> @ids::jsonb",
                    ("d", order),
                    ("ids", JsonSerializer.Serialize(new[] { fractionalLine.LineId }))));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ALineSkippedAtReservationIsNeverShippedEvenIfItWouldPassNow()
    {
        var world = await OpenWorldAsync();
        try
        {
            var tracked = await VariantAsync(world, "SKP1");
            var plain = await VariantAsync(world, "SKP2");
            await SetTrackingAsync(CreateManager(world.Factory), tracked, "Lot");
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(tracked, 2), Line(plain, 3) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await DrainAsync(world);
            // La de lote también reserva demanda (tarjeta 945), aunque el ledger no la mueva.
            Assert.Equal(["Open:2", "Open:3"], (await ReservationsAsync(world, order)).Split(',').Order(StringComparer.Ordinal));

            // Después de reservar, el rastreo se apaga: la línea apartada ya pasaría el filtro, pero sigue apartada.
            await ExecuteAsync(world.Database, "UPDATE wms.variant_profiles SET tracking = 'None' WHERE variant_id = @v", ("v", tracked));
            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await DrainAsync(world);

            Assert.Equal(-3m, await OnHandAsync(world, plain));
            Assert.Equal(0m, await OnHandAsync(world, tracked));
            Assert.Equal(1L, await MovementsAsync(world, "Ship", "Order"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AReservedLineIsShippedEvenIfTheFilterWouldNowSkipIt()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "RSV1");
            var order = Guid.CreateVersion7();
            var line = Line(variant, 2);
            await OrderEventAsync(world, "created", order, 1, [line]);
            await DrainAsync(world);
            Assert.Equal("Open:2", await ReservationsAsync(world, order));

            // El evento de preparado trae la línea como servicio: el filtro la apartaría hoy, pero se reservó y se descuenta.
            await OrderEventAsync(world, "prepared", order, 2, [line with { Kind = "Service" }], origin: "Manual");
            await DrainAsync(world);

            Assert.Equal(-2m, await OnHandAsync(world, variant));
            Assert.Equal("Consumed:2", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    // Tarjeta 945: lote y serie no se pueden mover en el inventario básico, pero el pedido sí las pide y la demanda las resta.
    [Theory]
    [InlineData("Lot")]
    [InlineData("Serial")]
    public async Task ALotOrSerialLineReservesDemandAndMovesNothing(string tracking)
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DMD1");
            await SetTrackingAsync(CreateManager(world.Factory), variant, tracking);
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 3) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await DrainAsync(world);

            Assert.Equal("Open:3", await ReservationsAsync(world, order));
            Assert.Equal("Reserved", await StateAsync(world, "Order", order));

            await OrderEventAsync(world, "created", order, 1, lines);
            await DrainAsync(world);
            Assert.Equal("Open:3", await ReservationsAsync(world, order));

            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await DrainAsync(world);

            Assert.Equal("Consumed:3", await ReservationsAsync(world, order));
            Assert.Equal("TakenOutByPrepare", await StateAsync(world, "Order", order));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.stock_movements"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task EditingAndCancellingALotLineLeavesNothingOpen()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DMD2");
            await SetTrackingAsync(CreateManager(world.Factory), variant, "Lot");
            var order = Guid.CreateVersion7();
            var line = Line(variant, 3);
            await OrderEventAsync(world, "created", order, 1, [line]);
            await OrderEventAsync(world, "edited", order, 2, [line with { Quantity = 5 }]);
            await DrainAsync(world);

            Assert.Equal("Released:3,Open:5", await ReservationsAsync(world, order));

            await OrderEventAsync(world, "cancelled", order, 3, fromPlatform: false);
            await DrainAsync(world);

            Assert.Equal("Released:3,Released:5", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task AQuantityBeyondTheProfilePrecisionReservesDemand()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DMD3");
            var order = Guid.CreateVersion7();
            var lines = new[] { Line(variant, 1.5m) };
            await OrderEventAsync(world, "created", order, 1, lines);
            await DrainAsync(world);

            Assert.Equal("Open:1.5", await ReservationsAsync(world, order));

            await OrderEventAsync(world, "prepared", order, 2, lines, origin: "Manual");
            await DrainAsync(world);

            Assert.Equal("Consumed:1.5", await ReservationsAsync(world, order));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.stock_movements"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    private static Task<string> OpenByLineAsync(World world, Guid orderId) =>
        ScalarAsync<string>(
            world.Database,
            """
            SELECT coalesce(string_agg(demand_line_id::text || ':' || trim_scale(quantity)::text, ',' ORDER BY quantity), '')
            FROM wms.reservations WHERE tenant_id = @t AND demand_id = @d AND status = 'Open'
            """,
            ("t", Tenant),
            ("d", orderId));

    // Desmarcar o desarchivar vuelve a reservar la línea de lote desde su última reserva consumida: no tiene movimientos de donde leer.
    [Theory]
    [InlineData("prepared", "unprepared")]
    [InlineData("archived", "unarchived")]
    public async Task UndoingADeliveryReservesTheLotLineAgain(string deliver, string undo)
    {
        var world = await OpenWorldAsync();
        try
        {
            var plain = await VariantAsync(world, "DMD6");
            var tracked = await VariantAsync(world, "DMD7");
            await SetTrackingAsync(CreateManager(world.Factory), tracked, "Lot");
            var order = Guid.CreateVersion7();
            var plainLine = Line(plain, 2);
            var trackedLine = Line(tracked, 3);
            var lines = new[] { plainLine, trackedLine };
            var expected = $"{plainLine.LineId}:2,{trackedLine.LineId}:3";
            await OrderEventAsync(world, "created", order, 1, lines);

            var version = 1L;
            for (var round = 1; round <= 2; round++)
            {
                var archived = deliver == "archived";
                await OrderEventAsync(
                    world, deliver, order, ++version, lines, isPrepared: archived ? false : null, origin: archived ? null : "Manual");
                await OrderEventAsync(world, undo, order, ++version, isPrepared: archived ? false : null);
                await DrainAsync(world);

                Assert.Equal(expected, await OpenByLineAsync(world, order));
                Assert.Equal((long)round, await MovementsAsync(world, "Reversal", "Order"));
            }
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    // Quotations no limita los decimales: una cantidad que la columna (numeric(18,6)) guardaría como 0 no abre demanda ni traba el evento.
    [Fact]
    public async Task AQuantityThatRoundsToZeroOpensNoDemandAndTheRestReserves()
    {
        var world = await OpenWorldAsync();
        try
        {
            var tiny = await VariantAsync(world, "DMD8");
            var plain = await VariantAsync(world, "DMD9");
            var order = Guid.CreateVersion7();
            var tinyLine = Line(tiny, 0.0000001m);
            await OrderEventAsync(world, "created", order, 1, [tinyLine, Line(plain, 2)]);

            await DrainAsync(world);

            Assert.Equal("Open:2", await ReservationsAsync(world, order));
            Assert.Equal("Reserved", await StateAsync(world, "Order", order));
            Assert.Equal(
                1L,
                await ScalarAsync<long>(
                    world.Database,
                    "SELECT count(*) FROM wms.document_stock_states WHERE document_id = @d AND skipped_line_ids @> @ids::jsonb",
                    ("d", order),
                    ("ids", JsonSerializer.Serialize(new[] { tinyLine.LineId }))));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    // Un pedido que reservó antes de la tarjeta 945: la línea quedó apartada y sin reserva; la primera edición se la abre.
    [Fact]
    public async Task AnOrderReservedWithoutDemandGetsItWhenEdited()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DMD4");
            await SetTrackingAsync(CreateManager(world.Factory), variant, "Lot");
            var order = Guid.CreateVersion7();
            var line = Line(variant, 3);
            await ExecuteAsync(
                world.Database,
                """
                INSERT INTO wms.document_stock_states (tenant_id, document_type, document_id, last_version, status, skipped_line_ids, updated_at)
                VALUES (@t, 'Order', @d, 1, 'Reserved', @ids::jsonb, now())
                """,
                ("t", Tenant),
                ("d", order),
                ("ids", JsonSerializer.Serialize(new[] { line.LineId })));
            await OrderEventAsync(world, "edited", order, 2, [line with { Quantity = 5 }]);

            await DrainAsync(world);

            Assert.Equal("Open:5", await ReservationsAsync(world, order));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    [Fact]
    public async Task ALotLineOfAPurchaseOrAPosSaleOpensNoDemand()
    {
        var world = await OpenWorldAsync();
        try
        {
            var variant = await VariantAsync(world, "DMD5");
            await SetTrackingAsync(CreateManager(world.Factory), variant, "Lot");
            var purchase = Guid.CreateVersion7();
            await PurchaseReceivedAsync(world, purchase, [Line(variant, 3)]);
            var sale = Guid.CreateVersion7();
            await PosCreatedAsync(world, sale, [Line(variant, 1)]);

            await DrainAsync(world);

            Assert.Equal("Received", await StateAsync(world, "PurchaseOrder", purchase));
            Assert.Equal("Shipped", await StateAsync(world, "PosSale", sale));
            Assert.Equal(0L, await ScalarAsync<long>(world.Database, "SELECT count(*) FROM wms.reservations"));
        }
        finally
        {
            await DisposeAsync(world);
        }
    }

    private static Task<int> InsertRawAsync(
        World world, string eventName, Guid documentId, string idName, long version, DateTimeOffset at, Dictionary<string, object?> extra)
    {
        var payload = new Dictionary<string, object?>
        {
            ["tenantId"] = Tenant,
            [idName] = documentId,
            ["version"] = version,
            ["occurredAt"] = at,
        };
        foreach (var (key, value) in extra)
        {
            payload[key] = value;
        }

        return ExecuteAsync(
            world.Database,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES (@id, @event, @payload::jsonb, @correlation, @occurredAt, 0)
            """,
            ("id", Guid.CreateVersion7()),
            ("event", eventName),
            ("payload", JsonSerializer.Serialize(payload)),
            ("correlation", documentId.ToString("D", CultureInfo.InvariantCulture)),
            ("occurredAt", at));
    }

    private static InventoryMessage Message(World world, string eventName, string idName, Guid documentId, Guid variant)
    {
        var at = world.NextAt();
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tenantId"] = Tenant,
            [idName] = documentId,
            ["version"] = 1,
            ["occurredAt"] = at,
            ["lines"] = Lines([Line(variant, 1)]),
        });
        return new InventoryMessage(Guid.CreateVersion7(), eventName, payload, at, 1);
    }

    // Lo que hace el procesador por mensaje, sin el reclamo: dos scopes, cada uno con su transacción, para forzar la carrera.
    private static async Task ApplyDirectlyAsync(World world, InventoryMessage message)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<IInventoryEventApplier>().ApplyAsync(message, Ct);
        await unitOfWork.SaveChangesAsync(Ct);
    }
}
