using Modules.Wms.Domain;
using Modules.Wms.Domain.Outbound;

namespace Modules.Wms.UnitTests.Outbound;

/// <summary>T5 §5.2 y §5.1: el pedido de salida es puro (el estado sale de las líneas) y las reglas por fuente tienen un default.</summary>
public sealed class OutboundOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static OutboundOrder Release(params OutboundLineSnapshot[] lines) =>
        OutboundOrder.Release(
            Tenant, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "PED-1", "Cliente", null, "Shopify", 3, null,
            OutboundReleaseVia.Supervisor, Guid.CreateVersion7(), lines, Now);

    private static OutboundLineSnapshot Line(decimal quantity = 5m, bool physical = true, bool withVariant = true) =>
        new(Guid.CreateVersion7(), withVariant ? Guid.CreateVersion7() : null, quantity, physical);

    [Fact]
    public void OutboundOrderStatusIsDerivedFromLines()
    {
        var order = Release(Line(5m), Line(3m));
        Assert.Equal(OutboundOrderStatus.Pending, order.Status);

        // Una línea completa y otra sin nada que apartar: Short.
        order.ApplyAllocationPass([new(order.Lines[0].Id, 5m, 0m), new(order.Lines[1].Id, 0m, 0m)]);
        Assert.Equal(OutboundOrderStatus.Short, order.Status);
        Assert.Equal(OutboundLineStatus.Allocated, order.Lines[0].LineStatus);
        Assert.Equal(3m, order.Lines[1].QuantityShort);

        // Completar lo que faltaba la deja Allocated.
        order.ApplyAllocationPass([new(order.Lines[1].Id, 3m, 0m)]);
        Assert.Equal(OutboundOrderStatus.Allocated, order.Status);

        // Una línea que espera reposición mantiene el pedido en Pending.
        var waiting = Release(Line(4m));
        waiting.ApplyAllocationPass([new(waiting.Lines[0].Id, 1m, 3m)]);
        Assert.Equal(OutboundLineStatus.Awaiting, waiting.Lines[0].LineStatus);
        Assert.Equal(OutboundOrderStatus.Pending, waiting.Status);
        Assert.Equal(0m, waiting.Lines[0].QuantityShort);
    }

    [Fact]
    public void AReplenishThatArrivesMovesTheLineToAllocated()
    {
        var order = Release(Line(8m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 3m, 5m)]);

        order.ApplyReplenishment([new(order.Lines[0].Id, 5m, 5m)]);

        Assert.Equal((8m, 0m, OutboundLineStatus.Allocated, OutboundOrderStatus.Allocated),
            (order.Lines[0].QuantityAllocated, order.Lines[0].QuantityAwaiting, order.Lines[0].LineStatus, order.Status));
    }

    // Spec T8 §5.5: lo que el CrossDock confirmó llegó a empaque: deja de esperar, pasa a asignado y cuenta como entregado.
    [Fact]
    public void ApplyCrossDockMovesAwaitingToAllocatedAndPicked()
    {
        var order = Release(Line(8m), Line(2m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 3m, 5m), new(order.Lines[1].Id, 0m, 2m)]);
        var version = order.Version;

        order.ApplyCrossDock([new(order.Lines[0].Id, 5m, 5m), new(order.Lines[1].Id, 2m, 2m)]);

        Assert.Equal((8m, 0m, 5m, OutboundLineStatus.Allocated),
            (order.Lines[0].QuantityAllocated, order.Lines[0].QuantityAwaiting, order.Lines[0].QuantityPicked, order.Lines[0].LineStatus));
        Assert.Equal((2m, 0m, 2m), (order.Lines[1].QuantityAllocated, order.Lines[1].QuantityAwaiting, order.Lines[1].QuantityPicked));
        Assert.Equal((OutboundOrderStatus.Picking, version + 1), (order.Status, order.Version));

        // Todo lo pedido entregado en empaque deja el pedido Picked, que es lo que crea el Pack.
        var whole = Release(Line(4m));
        whole.ApplyAllocationPass([new(whole.Lines[0].Id, 0m, 4m)]);
        whole.ApplyCrossDock([new(whole.Lines[0].Id, 4m, 4m)]);
        Assert.Equal(OutboundOrderStatus.Picked, whole.Status);
    }

    [Fact]
    public void ACrossDockThatDidNotArriveLeavesTheLineShortWithNothingPicked()
    {
        var order = Release(Line(5m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 0m, 5m)]);

        order.ApplyCrossDock([new(order.Lines[0].Id, 2m, 5m)]);

        Assert.Equal((2m, 0m, 2m, 3m), (
            order.Lines[0].QuantityAllocated, order.Lines[0].QuantityAwaiting, order.Lines[0].QuantityPicked, order.Lines[0].QuantityShort));
        Assert.Equal(OutboundOrderStatus.Short, order.Status);

        // Nada llegó: ni asignado ni entregado.
        var nothing = Release(Line(5m));
        nothing.ApplyAllocationPass([new(nothing.Lines[0].Id, 0m, 5m)]);
        nothing.ApplyCrossDock([new(nothing.Lines[0].Id, 0m, 5m)]);
        Assert.Equal((0m, 0m, OutboundOrderStatus.Short), (nothing.Lines[0].QuantityAllocated, nothing.Lines[0].QuantityPicked, nothing.Status));
    }

    [Fact]
    public void ApplyCrossDockLeavesACancelledOrderAloneAndRejectsAPackedOne()
    {
        var cancelled = Release(Line(5m));
        cancelled.ApplyAllocationPass([new(cancelled.Lines[0].Id, 0m, 5m)]);
        cancelled.Cancel("Cliente desistió", Now);
        var version = cancelled.Version;
        cancelled.ApplyCrossDock([new(cancelled.Lines[0].Id, 5m, 5m)]);
        Assert.Equal((0m, version), (cancelled.Lines[0].QuantityPicked, cancelled.Version));

        // Un pedido empacado no puede tener un CrossDock abierto: es un defecto del llamador.
        var packed = Release(Line(2m));
        packed.ApplyAllocationPass([new(packed.Lines[0].Id, 2m, 0m)]);
        packed.ApplyPicked(packed.Lines[0].Id, 2m);
        packed.MarkPacked(new Dictionary<Guid, decimal> { [packed.Lines[0].Id] = 2m }, Guid.CreateVersion7(), Now);
        Assert.Throws<InvalidOperationException>(() => packed.ApplyCrossDock([new(packed.Lines[0].Id, 0m, 0m)]));
    }

    [Fact]
    public void AReplenishThatCameUpShortLeavesTheLineAndTheOrderShort()
    {
        var order = Release(Line(8m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 3m, 5m)]);

        order.ApplyReplenishment([new(order.Lines[0].Id, 2m, 5m)]);

        Assert.Equal((5m, 0m, 3m), (order.Lines[0].QuantityAllocated, order.Lines[0].QuantityAwaiting, order.Lines[0].QuantityShort));
        Assert.Equal((OutboundLineStatus.Short, OutboundOrderStatus.Short), (order.Lines[0].LineStatus, order.Status));
        // Quien llama corre la estrategia otra vez: el pedido Short se puede asignar.
        order.EnsureCanAllocate();
    }

    [Fact]
    public void AnotherOpenReplenishKeepsTheLineAwaiting()
    {
        var order = Release(Line(8m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 0m, 8m)]);

        order.ApplyReplenishment([new(order.Lines[0].Id, 3m, 3m)]);

        Assert.Equal((3m, 5m, OutboundLineStatus.Awaiting, OutboundOrderStatus.Pending),
            (order.Lines[0].QuantityAllocated, order.Lines[0].QuantityAwaiting, order.Lines[0].LineStatus, order.Status));
    }

    [Fact]
    public void ACancelledOrderIsNotTouchedByAClosingReplenish()
    {
        var order = Release(Line(8m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 0m, 8m)]);
        order.Cancel("anulado", Now);
        var version = order.Version;

        order.ApplyReplenishment([new(order.Lines[0].Id, 8m, 8m)]);

        Assert.Equal((OutboundOrderStatus.Cancelled, OutboundLineStatus.Cancelled, version, 0m),
            (order.Status, order.Lines[0].LineStatus, order.Version, order.Lines[0].QuantityAllocated - 0m));
    }

    // T6 §5.11: lo tomado deja el pedido Picking y lo entregado en empaque, Picked.
    [Fact]
    public void OutboundOrderGoesPickingThenPicked()
    {
        var order = Release(Line(5m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 5m, 0m)]);
        Assert.Equal(OutboundOrderStatus.Allocated, order.Status);

        order.ObservePicking(anyTaken: true);
        Assert.Equal(OutboundOrderStatus.Picking, order.Status);

        var version = order.Version;
        order.ApplyPicked(order.Lines[0].Id, 2m);
        Assert.Equal((2m, OutboundOrderStatus.Picking), (order.Lines[0].QuantityPicked, order.Status));
        Assert.True(order.Version > version);

        // Lo entregado basta para seguir en Picking aunque el Pick ya no tenga nada tomado.
        order.ObservePicking(anyTaken: false);
        Assert.Equal(OutboundOrderStatus.Picking, order.Status);

        order.ApplyPicked(order.Lines[0].Id, 3m);
        Assert.Equal((5m, OutboundOrderStatus.Picked), (order.Lines[0].QuantityPicked, order.Status));
        order.ObservePicking(anyTaken: false);
        Assert.Equal(OutboundOrderStatus.Picked, order.Status);

        Assert.Throws<InvalidOperationException>(() => order.ApplyPicked(order.Lines[0].Id, 1m));
    }

    [Fact]
    public void ShortStillWinsOverPicking()
    {
        var order = Release(Line(5m), Line(3m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 5m, 0m), new(order.Lines[1].Id, 0m, 0m)]);

        order.ObservePicking(anyTaken: true);
        Assert.Equal(OutboundOrderStatus.Short, order.Status);

        order.ApplyPicked(order.Lines[0].Id, 5m);
        Assert.Equal(OutboundOrderStatus.Short, order.Status);
    }

    // V-9: soltar lo asignado (faltante de picking, línea cancelada) baja allocated, deja la línea Short y admite asignar otra vez.
    [Fact]
    public void ReleasingAllocatedLeavesTheLineShortAndAllowsAllocating()
    {
        var order = Release(Line(5m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 5m, 0m)]);
        order.ObservePicking(anyTaken: true);
        var version = order.Version;

        order.ReleaseAllocated([new OutboundLineRelease(order.Lines[0].Id, 2m)]);

        Assert.Equal((3m, 2m, OutboundLineStatus.Short, OutboundOrderStatus.Short),
            (order.Lines[0].QuantityAllocated, order.Lines[0].QuantityShort, order.Lines[0].LineStatus, order.Status));
        Assert.True(order.Version > version);
        order.EnsureCanAllocate();

        order.ApplyAllocationPass([new(order.Lines[0].Id, 2m, 0m)]);
        Assert.Equal(OutboundOrderStatus.Allocated, order.Status);
    }

    [Fact]
    public void PickingAndPickedOnlyAllowCancel()
    {
        var order = Release(Line(2m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 2m, 0m)]);

        order.ObservePicking(anyTaken: true);
        Assert.Equal([OutboundAction.Cancel], order.AllowedActions);
        Assert.Throws<OutboundTransitionException>(() => order.EnsureCanAllocate());

        order.ApplyPicked(order.Lines[0].Id, 2m);
        Assert.Equal(OutboundOrderStatus.Picked, order.Status);
        Assert.Equal([OutboundAction.Cancel], order.AllowedActions);
        Assert.Throws<OutboundTransitionException>(() => order.EnsureCanAllocate());
    }

    [Fact]
    public void ReleaseNeedsPhysicalLinesWithVariant()
    {
        var error = Assert.Throws<WmsDomainException>(() => Release(Line(physical: false), Line(withVariant: false)));
        Assert.Equal("wms.outbound.no_physical_lines", error.Code);

        // Las de servicio y las sin variante no entran; la física sí.
        var order = Release(Line(2m), Line(physical: false), Line(withVariant: false));
        Assert.Single(order.Lines);
        Assert.Equal(2m, order.Lines[0].QuantityRequested);
    }

    [Fact]
    public void CancelClosesEveryLineAndRefusesASecondCancel()
    {
        var order = Release(Line());

        order.Cancel("anulado", Now);

        Assert.Equal(OutboundOrderStatus.Cancelled, order.Status);
        Assert.All(order.Lines, line => Assert.Equal(OutboundLineStatus.Cancelled, line.LineStatus));
        Assert.Empty(order.AllowedActions);
        var second = Assert.Throws<OutboundTransitionException>(() => order.Cancel("otra vez", Now));
        Assert.Equal("wms.outbound.invalid_transition", second.Code);
    }

    [Fact]
    public void AllocatedOrdersCannotBeAllocatedAgain()
    {
        var order = Release(Line(2m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 2m, 0m)]);

        Assert.Equal([OutboundAction.Cancel], order.AllowedActions);
        Assert.Throws<OutboundTransitionException>(() => order.EnsureCanAllocate());
    }

    [Fact]
    public void MarkSourceChangedOnlyMovesForward()
    {
        var order = Release(Line());

        order.MarkSourceChanged(3, Now);
        Assert.False(order.SourceChanged);

        order.MarkSourceChanged(4, Now);
        Assert.True(order.SourceChanged);
        Assert.Equal(4, order.SourceVersion);
    }

    [Fact]
    public void NoRuleMeansManualAndSupervisor()
    {
        var rule = OutboundRule.DefaultFor(Tenant, "Store");

        Assert.Equal(OutboundReleaseMode.Manual, rule.ReleaseMode);
        Assert.Equal(OutboundAllocationMode.Supervisor, rule.AllocationMode);
        Assert.Null(rule.WarehouseId);
        Assert.Equal(["Manual", "Shopify", "Store", "Quotation", "Wholesale"], OutboundSources.All);
    }

    [Fact]
    public void AutoReleaseNeedsAResolvableWarehouse()
    {
        var principal = Guid.CreateVersion7();

        var error = Assert.Throws<WmsDomainException>(() =>
            OutboundRule.Create(Tenant, "Shopify", OutboundReleaseMode.Auto, OutboundAllocationMode.Rules, null, null, Now));
        Assert.Equal("wms.outbound.rule_invalid", error.Code);

        var fromPrincipal = OutboundRule.Create(Tenant, "Shopify", OutboundReleaseMode.Auto, OutboundAllocationMode.Rules, null, principal, Now);
        Assert.Equal(principal, fromPrincipal.ResolveWarehouse(principal));
        Assert.Null(fromPrincipal.ResolveWarehouse(null));

        // La regla manual no necesita bodega.
        OutboundRule.Create(Tenant, "Shopify", OutboundReleaseMode.Manual, OutboundAllocationMode.Supervisor, null, null, Now);
    }

    // --- T7 §5.4: el empaque ---

    private static OutboundOrder Picked(decimal quantity = 5m)
    {
        var order = Release(Line(quantity));
        order.ApplyAllocationPass([new(order.Lines[0].Id, quantity, 0m)]);
        order.ApplyPicked(order.Lines[0].Id, quantity);
        Assert.Equal(OutboundOrderStatus.Picked, order.Status);
        return order;
    }

    [Fact]
    public void OutboundOrderGoesPackedOnlyFromPicked()
    {
        var member = Guid.CreateVersion7();
        var picking = Release(Line(5m));
        picking.ApplyAllocationPass([new(picking.Lines[0].Id, 5m, 0m)]);
        picking.ApplyPicked(picking.Lines[0].Id, 2m);
        var early = Assert.Throws<OutboundTransitionException>(
            () => picking.MarkPacked(new Dictionary<Guid, decimal> { [picking.Lines[0].Id] = 2m }, member, Now));
        Assert.Equal(WmsErrorCodes.OutboundInvalidTransition, early.Code);

        var order = Picked();
        var version = order.Version;
        order.MarkPacked(new Dictionary<Guid, decimal> { [order.Lines[0].Id] = 5m }, member, Now);

        Assert.Equal(
            (OutboundOrderStatus.Packed, 5m, (DateTimeOffset?)Now, (Guid?)member),
            (order.Status, order.Lines[0].QuantityPacked, order.PackedAt, order.PackedBy));
        Assert.True(order.Version > version);
        Assert.Equal([OutboundAction.Cancel, OutboundAction.Dispatch], order.AllowedActions);
        Assert.Throws<OutboundTransitionException>(
            () => order.MarkPacked(new Dictionary<Guid, decimal> { [order.Lines[0].Id] = 5m }, member, Now));
    }

    [Fact]
    public void RecomputeKeepsPacked()
    {
        var order = Picked();
        order.MarkPacked(new Dictionary<Guid, decimal> { [order.Lines[0].Id] = 5m }, Guid.CreateVersion7(), Now);

        order.Recompute();
        order.ObservePicking(anyTaken: false);

        Assert.Equal(OutboundOrderStatus.Packed, order.Status);
    }

    // V-4: lo que falta en la estación ya contaba como entregado; soltarlo baja lo entregado y lo asignado, y el pedido pasa por Short, que admite
    // asignar otra vez.
    [Fact]
    public void ReleasingFromPackingLowersPickedAndLeavesTheOrderShort()
    {
        var order = Picked(5m);
        var version = order.Version;

        order.ReleaseFromPacking([new OutboundLineRelease(order.Lines[0].Id, 2m)]);

        Assert.Equal(
            (3m, 3m, 2m, OutboundLineStatus.Short, OutboundOrderStatus.Short),
            (order.Lines[0].QuantityPicked, order.Lines[0].QuantityAllocated, order.Lines[0].QuantityShort, order.Lines[0].LineStatus,
             order.Status));
        Assert.True(order.Version > version);
        order.EnsureCanAllocate();
        Assert.Throws<InvalidOperationException>(() => order.ReleaseFromPacking([new OutboundLineRelease(order.Lines[0].Id, 4m)]));
    }

    [Fact]
    public void AcceptingASourceVersionDoesNotFlagAChange()
    {
        var order = Picked();
        order.MarkSourceChanged(9, Now);
        Assert.True(order.SourceChanged);

        order.AcceptSourceVersion(12, Now);

        Assert.Equal((12L, false), (order.SourceVersion, order.SourceChanged));
    }

    // --- T7b ---

    private static OutboundOrder Packed()
    {
        var order = Picked();
        order.MarkPacked(new Dictionary<Guid, decimal> { [order.Lines[0].Id] = 5m }, Guid.CreateVersion7(), Now);
        return order;
    }

    [Fact]
    public void AnOrderIsStagedOnlyFromPackedAndKeepsItAcrossRecomputes()
    {
        Assert.False(Picked().MarkStaged());
        var order = Packed();

        Assert.True(order.MarkStaged());
        order.Recompute();

        Assert.Equal(OutboundOrderStatus.Staged, order.Status);
        Assert.Equal([OutboundAction.Cancel, OutboundAction.Dispatch], order.AllowedActions);
        Assert.False(order.MarkStaged());
    }

    [Fact]
    public void ShippingNeedsPackedOrStagedAndIsTerminal()
    {
        Assert.Throws<OutboundTransitionException>(() => Picked().MarkShipped(Guid.CreateVersion7(), null, null, Now));
        var member = Guid.CreateVersion7();
        var order = Packed();

        order.MarkShipped(member, " Servientrega ", " GUIA-1 ", Now);

        Assert.Equal(
            (OutboundOrderStatus.Shipped, (Guid?)member, (DateTimeOffset?)Now, "Servientrega", "GUIA-1"),
            (order.Status, order.ShippedBy, order.ShippedAt, order.CarrierName, order.TrackingNumber));
        Assert.Empty(order.AllowedActions);
        Assert.Throws<OutboundTransitionException>(() => order.Cancel("tarde", Now));
    }

    [Fact]
    public void AcceptShortWaivesWhatIsNotAllocatedAndMarksTheOrderPartial()
    {
        var order = Release(Line(5m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 3m, 0m)]);
        order.ApplyPicked(order.Lines[0].Id, 3m);
        Assert.Equal(OutboundOrderStatus.Short, order.Status);
        Assert.Equal([OutboundAction.Allocate, OutboundAction.Cancel], order.AllowedActions);
        Assert.Equal(
            [OutboundAction.Allocate, OutboundAction.Cancel, OutboundAction.AcceptShort], order.ActionsWith(partialDispatchEnabled: true));

        var waived = order.AcceptShort();

        Assert.Equal(2m, Assert.Single(waived).Quantity);
        Assert.Equal(
            (OutboundOrderStatus.Picked, true, 2m, 3m, 0m),
            (order.Status, order.Partial, order.Lines[0].QuantityWaived, order.Lines[0].QuantityEffective, order.Lines[0].QuantityShort));
        Assert.Throws<OutboundTransitionException>(() => order.AcceptShort());
    }

    // D-12 (owner, 2026-12-02): con el despacho parcial apagado un pedido corto espera stock; nada lo cancela solo.
    [Fact]
    public void AShortOrderWaitsForStockWithoutTheSwitch()
    {
        var order = Release(Line(5m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 3m, 0m)]);
        order.Recompute();

        Assert.Equal(OutboundOrderStatus.Short, order.Status);
        Assert.DoesNotContain(OutboundAction.AcceptShort, order.ActionsWith(partialDispatchEnabled: false));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 2m, 0m)]);
        Assert.Equal(OutboundOrderStatus.Allocated, order.Status);
    }

    // Revisión final T7 B2: renunciar a todo con nada asignado dejaba el pedido Picked y vacío, sin Pack que lo termine ni nada que despachar.
    // No se ofrece y responde la transición inválida (código existente); el pedido se cancela o espera stock.
    [Fact]
    public void AcceptShortWithNothingAllocatedIsRejected()
    {
        var order = Release(Line(5m));
        order.ApplyAllocationPass([new(order.Lines[0].Id, 0m, 0m)]);
        order.Recompute();
        Assert.Equal(OutboundOrderStatus.Short, order.Status);

        Assert.DoesNotContain(OutboundAction.AcceptShort, order.ActionsWith(partialDispatchEnabled: true));
        Assert.Throws<OutboundTransitionException>(() => order.AcceptShort());
        Assert.Equal((OutboundOrderStatus.Short, false, 0m), (order.Status, order.Partial, order.Lines[0].QuantityWaived));
    }
}
