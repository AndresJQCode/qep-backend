using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Outbound;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>La liberación automática por regla (spec T5 §5.1, §6.2, D-4): el aplicador del inventario básico libera el pedido en la misma
/// transacción que lo reserva, con el sistema de actor. Los eventos entran por el mismo aplicador que usa el consumidor.</summary>
public sealed class OutboundAutoReleaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnAutoRuleReleasesInTheSameTransactionAsTheReservation()
    {
        await using var f = await OutboundFixture.CreateAsync();
        // Sin bodega en la regla, la regla Auto necesita una principal activa que resolver (T5 §5.1): se marca la única que hay.
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET is_principal = true WHERE id = @w", ("w", f.WarehouseId));
        await f.SetRuleAsync("Shopify", "Auto", "Supervisor");
        var order = f.UnseenOrder([f.Line(5)]);

        // Un mensaje que no se confirma no deja ni la reserva ni la liberación: son una sola transacción.
        await f.ApplyCreatedAsync(order, commit: false);
        Assert.Null(await f.StateOfAsync(order.Id));
        Assert.Null(await f.OutboundOfAsync(order.Id));

        await f.ApplyCreatedAsync(order);

        Assert.Equal("HandedToOutbound", await f.StateOfAsync(order.Id));
        var outbound = await f.OutboundOfAsync(order.Id);
        Assert.NotNull(outbound);
        // La bodega es la principal en el momento de liberar: la regla no nombró ninguna y la reserva aprovisionó la única que hay.
        Assert.Equal(("Pending", "Rule", "Shopify", f.WarehouseId, Guid.Empty), (outbound.Value.Status, outbound.Value.Via, outbound.Value.Source, outbound.Value.Warehouse, outbound.Value.ReleasedBy));
        // Con la regla de asignación en Supervisor nada se aparta solo: la demanda sigue entera y nadie tocó `reserved`.
        Assert.Equal("Open:5", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal("", await f.ReservationsAsync(order.Id, located: true));
        Assert.Equal(0m, await f.TotalReservedAsync());
        var dto = await f.GetAsync(outbound.Value.Id);
        Assert.Equal("Rule", dto.ReleasedVia);
        Assert.Equal(order.Number, dto.OrderNumber);
        Assert.Equal("Cliente SA", dto.CustomerName);
        Assert.Equal(["allocate", "cancel"], dto.AllowedActions);
    }

    [Fact]
    public async Task WithoutARuleTheOrderStaysReservedForTheSupervisor()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = f.UnseenOrder([f.Line(5)]);

        await f.ApplyCreatedAsync(order);

        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
        Assert.Null(await f.OutboundOfAsync(order.Id));
    }

    [Fact]
    public async Task AnAutoRuleOfAnotherSourceDoesNotRelease()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.SetRuleAsync("Store", "Auto", "Rules", f.WarehouseId);
        await f.SetRuleAsync("Manual", "Manual", "Rules");
        var order = f.UnseenOrder([f.Line(5)], source: "Shopify");

        await f.ApplyCreatedAsync(order);

        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
        Assert.Null(await f.OutboundOfAsync(order.Id));
        Assert.Equal("Open:5", await f.ReservationsAsync(order.Id, located: false));
    }

    [Fact]
    public async Task AutoReleaseWithRulesAllocatesAndWithSupervisorLeavesItPending()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 10);
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        await f.SetRuleAsync("Store", "Auto", "Supervisor", f.WarehouseId);
        var allocating = f.UnseenOrder([f.Line(6)], source: "Shopify");
        var waiting = f.UnseenOrder([f.Line(4)], source: "Store");

        await f.ApplyCreatedAsync(allocating);
        await f.ApplyCreatedAsync(waiting);

        var first = (await f.OutboundOfAsync(allocating.Id))!.Value;
        var second = (await f.OutboundOfAsync(waiting.Id))!.Value;
        Assert.Equal("Allocated", first.Status);
        Assert.Equal("Pending", second.Status);
        var dto = await f.GetAsync(first.Id);
        Assert.Equal(6m, dto.QuantityAllocated);
        Assert.Equal(f.Bin, dto.Lines.Single().Allocations.Single().LocationId);
        // Lo apartado sale de la demanda: reservado = asignado + demanda restante = pedido, y sólo el pedido asignado pesa en el saldo.
        Assert.Equal("Released:6", await f.ReservationsAsync(allocating.Id, located: false));
        Assert.Equal("Open:6", await f.ReservationsAsync(allocating.Id, located: true));
        Assert.Equal("Open:4", await f.ReservationsAsync(waiting.Id, located: false));
        Assert.Equal(6m, await f.ReservedAtAsync(f.Bin));
    }

    [Fact]
    public async Task AutoReleaseOfAWholesaleApprovedOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 3);
        await f.SetRuleAsync("Wholesale", "Auto", "Rules", f.WarehouseId);
        var order = f.UnseenOrder([f.Line(3)], source: "Wholesale");

        // Esperando la aprobación del mayorista no reserva ni libera nada.
        await f.ApplyCreatedAsync(order, awaitingWholesaleApproval: true);
        Assert.Null(await f.OutboundOfAsync(order.Id));

        // wholesale-approved no trae la fuente: es Wholesale por definición.
        await f.ApplyEventAsync(
            "quotations.order.wholesale-approved.v1",
            order.Id,
            2,
            new Dictionary<string, object?> { ["orderNumber"] = order.Number, ["lines"] = OutboundFixture.EventLines(order) });

        var outbound = (await f.OutboundOfAsync(order.Id))!.Value;
        Assert.Equal(("Allocated", "Wholesale", "Rule"), (outbound.Status, outbound.Source, outbound.Via));
        Assert.Equal("HandedToOutbound", await f.StateOfAsync(order.Id));
        Assert.Equal(3m, await f.ReservedAtAsync(f.Bin));
    }

    [Fact]
    public async Task AnAllocationFailureNeverParksTheReservation()
    {
        var shrinking = new ShrinkingCandidates();
        await using var f = await OutboundFixture.CreateAsync(services => shrinking.Install(services));
        await f.StockAsync(f.Bin, 10);
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        var order = f.UnseenOrder([f.Line(10)]);

        // El stock se mueve tres veces mientras se planea: la asignación se rinde, pero el mensaje se confirma.
        await f.ApplyCreatedAsync(order);

        Assert.Equal("HandedToOutbound", await f.StateOfAsync(order.Id));
        var outbound = (await f.OutboundOfAsync(order.Id))!.Value;
        Assert.Equal("Pending", outbound.Status);
        Assert.Equal("Open:10", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal(0m, await f.TotalReservedAsync());

        // El supervisor lo resuelve con «Asignar» cuando el stock se aquieta.
        shrinking.Enabled = false;
        var dto = await f.GetAsync(outbound.Id);
        var allocated = await f.AllocateAsync(outbound.Id, dto.Version);
        Assert.Equal("Allocated", allocated.Status);
        Assert.Equal(10m, await f.ReservedAtAsync(f.Bin));
    }

    [Fact]
    public async Task AutoReleaseIsAuditedWithTheSystemActor()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 2);
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        var order = f.UnseenOrder([f.Line(2)]);

        await f.ApplyCreatedAsync(order);

        var outbound = (await f.OutboundOfAsync(order.Id))!.Value;
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.released", outbound.Id.ToString()));
        Assert.Equal(
            "system",
            (await ScalarAsync<string>(
                f.Database,
                "SELECT actor_type::text FROM audit.entries WHERE action = 'wms.outbound.released' AND resource_id = @id",
                ("id", outbound.Id.ToString())))?.ToLowerInvariant());
        Assert.Equal(
            "Rule",
            await ScalarAsync<string>(
                f.Database,
                "SELECT changed_fields ->> 'releasedVia' FROM audit.entries WHERE action = 'wms.outbound.released' AND resource_id = @id",
                ("id", outbound.Id.ToString())));
        Assert.Equal(Guid.Empty, await ScalarAsync<Guid>(
            f.Database, "SELECT actor_id FROM audit.entries WHERE action = 'wms.outbound.released' AND resource_id = @id", ("id", outbound.Id.ToString())));
    }

    [Fact]
    public async Task AnInactiveRuleWarehouseKeepsTheOrderReservedWithoutFailing()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET is_active = false WHERE id = @w", ("w", f.WarehouseId));
        var order = f.UnseenOrder([f.Line(5)]);

        await f.ApplyCreatedAsync(order);

        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
        Assert.Null(await f.OutboundOfAsync(order.Id));
        Assert.Equal("Open:5", await f.ReservationsAsync(order.Id, located: false));
    }

    [Fact]
    public async Task AnOrderOfOnlyServicesIsNeverAutoReleased()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        var order = f.UnseenOrder([f.Line(1, physical: false)]);

        // Sin líneas físicas no hay nada que sacar de la bodega: el aplicador no lanza (el mensaje se reintentaría para siempre).
        await f.ApplyCreatedAsync(order);

        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
        Assert.Null(await f.OutboundOfAsync(order.Id));
    }

    [Fact]
    public async Task AnOrderAlreadyPreparedInQuotationsIsNotAutoReleased()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        var order = f.UnseenOrder([f.Line(5)]);
        // Quotations va por delante del evento: la consola ya preparó el pedido y el evento que lo dice llega detrás.
        f.Orders.Update(order.Id, current => current with { Fulfillment = WmsOrderFulfillment.Prepared, Version = 2 });

        await f.ApplyCreatedAsync(order);

        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
        Assert.Null(await f.OutboundOfAsync(order.Id));
    }

    // Tarjeta 719: el evento created se escribe en la transacción que crea el pedido, así que un pedido que el lector no encuentra es uno
    // eliminado. No se libera, y el deleted que llega detrás suelta la reserva.
    [Fact]
    public async Task ADeletedOrderIsNotAutoReleased()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        var line = f.Line(5);
        // Nunca entra a Orders: el lector responde null, como con un pedido eliminado.
        var order = new WmsSourceOrder(
            Guid.CreateVersion7(), "PED-7190", "Shopify", WmsOrderStatus.Open, WmsOrderFulfillment.NotPrepared, 1,
            "Cliente SA", "Transportadora", new DateOnly(2026, 11, 28),
            [new WmsOrderLine(line.LineId, line.VariantId, line.Quantity, line.Physical)]);

        await f.ApplyCreatedAsync(order);

        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
        Assert.Null(await f.OutboundOfAsync(order.Id));

        await f.ApplyEventAsync("quotations.order.deleted.v1", order.Id, 2, new Dictionary<string, object?> { ["quotationId"] = null });

        Assert.Equal("Released", await f.StateOfAsync(order.Id));
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: false));
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: true));
    }

    /// <summary>El lector de candidatos de la estrategia, con el stock «moviéndose»: cada lectura ve una unidad menos que la anterior, así que
    /// ninguna de las tres vueltas de la asignación confirma su plan y termina en <c>wms.outbound.allocation_contended</c>.</summary>
    private sealed class ShrinkingCandidates
    {
        private int _reads;

        public bool Enabled { get; set; } = true;

        public void Install(IServiceCollection services)
        {
            var descriptor = services.Single(service => service.ServiceType == typeof(IPickCandidateReader));
            var real = descriptor.ImplementationType!;
            services.Remove(descriptor);
            services.AddScoped<IPickCandidateReader>(provider =>
                new Decorator(this, (IPickCandidateReader)ActivatorUtilities.CreateInstance(provider, real)));
        }

        private sealed class Decorator(ShrinkingCandidates owner, IPickCandidateReader inner) : IPickCandidateReader
        {
            public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<AllocationCandidate>>> ReadAsync(
                Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
            {
                var real = await inner.ReadAsync(tenantId, warehouseId, ownerId, variantIds, cancellationToken);
                if (!owner.Enabled)
                {
                    return real;
                }

                var shrink = Interlocked.Increment(ref owner._reads) - 1;
                return real.ToDictionary(
                    pair => pair.Key,
                    pair => (IReadOnlyList<AllocationCandidate>)[.. pair.Value.Select(candidate => candidate with
                    {
                        Available = Math.Max(0m, candidate.Available - shrink),
                    })]);
            }

            public Task<IReadOnlyDictionary<Guid, Guid>> FindPickingBinsAsync(
                Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
                inner.FindPickingBinsAsync(tenantId, warehouseId, ownerId, variantIds, cancellationToken);
        }
    }
}
