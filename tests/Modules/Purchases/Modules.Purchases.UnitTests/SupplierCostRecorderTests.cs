using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 615, CA-3: confirmar una orden externa deja el costo confirmado en el vínculo del proveedor con esa variante (y lo crea si
/// no existía, como preferido si es el primero de la variante). Nunca toca Catalog: ni el costo ni el margen del producto cambian.
/// </summary>
public sealed class SupplierCostRecorderTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid SupplierId = PurchaseOrderTestData.SupplierId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;
    private static readonly DateTimeOffset Later = Now.AddHours(3);

    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierLookup _suppliers = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SupplierCostRecorder Recorder() => new(_links, _suppliers, _catalog, new SupplierProductPreference(_links));

    // El proveedor se vinculó con un mayorista después de enviar la orden: la orden sigue siendo externa (foto del envío).
    private void LinkTheSupplierToAWholesaler() =>
        _suppliers.Add(SupplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);

    // Una orden externa enviada con esas líneas (variante, pedido, costo pedido).
    private static PurchaseOrder Sent(params (Guid VariantId, decimal Quantity, decimal UnitCost)[] lines)
    {
        var order = PurchaseOrder.Create(
            TenantId,
            "OC-0001",
            SupplierId,
            null,
            "COP",
            null,
            [.. lines.Select(line => PurchaseOrderTestData.Line(line.Quantity, line.UnitCost, variantId: line.VariantId))],
            PurchaseOrderTestData.MemberId,
            Now);
        order.Send(PurchaseOrderTestData.MemberId, Now);
        return order;
    }

    // Confirma cada línea con lo que se dice (cantidad confirmada, costo confirmado), en el orden de las líneas.
    private static PurchaseOrder Confirmed(PurchaseOrder order, params (decimal Quantity, decimal UnitCost)[] confirmations)
    {
        order.Confirm(
            [.. order.Lines.Select((line, index) =>
                new PurchaseOrderLineConfirmation(line.Id, confirmations[index].Quantity, confirmations[index].UnitCost))],
            PurchaseOrderTestData.MemberId,
            Later);
        return order;
    }

    private SupplierProduct SeedExternal(Guid supplierId, Guid variantId, decimal cost = 100m, string? code = "TA-10") =>
        _links.Seed(SupplierProduct.ForExternal(TenantId, supplierId, variantId, code, SupplierCost.From(cost, "COP"), Now));

    [Fact]
    public async Task ConfirmingUpdatesTheCostOfTheLinkAndKeepsItsCode()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var link = SeedExternal(SupplierId, variant.VariantId, 100m);
        var another = SeedExternal(Guid.CreateVersion7(), variant.VariantId, 77m, "OTRO");
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (8m, 150m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal((150m, "COP", "TA-10", 2L, Later), (link.Cost?.UnitCost, link.Cost?.Currency, link.SupplierCode, link.Version, link.UpdatedAt));
        // El de otro proveedor no se toca.
        Assert.Equal((77m, 1L), (another.Cost?.UnitCost, another.Version));
        Assert.Equal(2, _links.Links.Count);
    }

    [Fact]
    public async Task ConfirmingTheSameCostChangesNothing()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var link = SeedExternal(SupplierId, variant.VariantId, 100m);
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (10m, 100m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal((1L, Now), (link.Version, link.UpdatedAt));
    }

    // Si el proveedor tiene varios vínculos hacia esa variante (un externo y uno de un mayorista que se desvinculó), todos reciben el costo.
    [Fact]
    public async Task EveryLinkOfTheSupplierToTheVariantGetsTheCost()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var external = SeedExternal(SupplierId, variant.VariantId, 100m);
        var unlinkedWholesaler = _links.Seed(SupplierProduct.LinkedTo(TenantId, SupplierId, Guid.CreateVersion7(), "OLD", variant.VariantId, Now));
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (10m, 180m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal((180m, 180m), (external.Cost?.UnitCost, unlinkedWholesaler.Cost?.UnitCost));
        Assert.Equal(2, _links.Links.Count);
    }

    // Tarjeta 680, CA-1: manda el vínculo vigente del proveedor, no la foto de la orden. El costo de un vínculo de mayorista sale de su
    // lista y nunca se escribe en la fila.
    [Fact]
    public async Task ASupplierLinkedAfterSendingKeepsItsListCostUntouched()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        LinkTheSupplierToAWholesaler();
        var wholesaler = _links.Seed(SupplierProduct.LinkedTo(TenantId, SupplierId, Guid.CreateVersion7(), "001", variant.VariantId, Now));
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (10m, 150m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal((null, 1L, Now), (wholesaler.Cost, wholesaler.Version, wholesaler.UpdatedAt));
        Assert.Same(wholesaler, Assert.Single(_links.Links));
    }

    [Fact]
    public async Task ASupplierLinkedAfterSendingDoesNotGetAnExternalLink()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        LinkTheSupplierToAWholesaler();
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (10m, 150m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Empty(_links.Links);
    }

    // Un externo del proveedor que hoy es mayorista sí es de costo guardado: recibe el costo y el de lista no.
    [Fact]
    public async Task AnExternalLinkOfASupplierLinkedAfterSendingStillTakesTheCost()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        LinkTheSupplierToAWholesaler();
        var external = SeedExternal(SupplierId, variant.VariantId, 100m);
        var wholesaler = _links.Seed(SupplierProduct.LinkedTo(TenantId, SupplierId, Guid.CreateVersion7(), "001", variant.VariantId, Now));
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (10m, 150m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal((150m, 2L), (external.Cost?.UnitCost, external.Version));
        Assert.Equal((null, 1L), (wholesaler.Cost, wholesaler.Version));
        Assert.Equal(2, _links.Links.Count);
    }

    [Fact]
    public async Task ConfirmingCreatesTheMissingLinkAsPreferred()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (10m, 120m));

        await Recorder().RecordAsync(order, Later, Ct);

        var link = Assert.Single(_links.Links);
        Assert.Equal(
            (TenantId, SupplierId, variant.VariantId, (string?)null, (Guid?)null, 120m, "COP", true),
            (link.TenantId, link.SupplierId, link.VariantId!.Value, link.SupplierCode, link.SupplierVariantId, link.Cost?.UnitCost, link.Cost?.Currency, link.IsPreferred));
        // El código queda nulo: la línea guarda el propio, no el del proveedor.
    }

    [Fact]
    public async Task AMissingLinkIsNotPreferredWhenAnotherSupplierAlreadyIs()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var first = SeedExternal(Guid.CreateVersion7(), variant.VariantId, 90m);
        first.SetPreferred(true, Now);
        var order = Confirmed(Sent((variant.VariantId, 10m, 100m)), (10m, 120m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal(2, _links.Links.Count);
        Assert.True(first.IsPreferred);
        Assert.False(_links.Links.Single(link => link.SupplierId == SupplierId).IsPreferred);
    }

    // Una línea rechazada (cantidad confirmada 0) no cuenta: ni actualiza el vínculo ni lo crea.
    [Fact]
    public async Task ARejectedLineDoesNotTouchTheLink()
    {
        var accepted = _catalog.Add("SEG-008", "Guante", 19m);
        var rejected = _catalog.Add("SEG-009", "Gafas", 19m);
        var link = SeedExternal(SupplierId, rejected.VariantId, 100m);
        var order = Confirmed(
            Sent((accepted.VariantId, 10m, 100m), (rejected.VariantId, 5m, 100m)), (10m, 110m), (0m, 500m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal((100m, 1L), (link.Cost?.UnitCost, link.Version));
        Assert.Equal(2, _links.Links.Count);
        Assert.Equal(110m, _links.Links.Single(candidate => candidate.VariantId == accepted.VariantId).Cost?.UnitCost);
    }

    [Fact]
    public async Task ALinkedOrderIsIgnored()
    {
        var order = PurchaseOrderTestData.LinkedOrder();

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Empty(_links.Links);
    }

    // Una variante que ya no existe no deja un vínculo huérfano.
    [Fact]
    public async Task ADeletedVariantDoesNotLeaveALink()
    {
        var alive = _catalog.Add("SEG-008", "Guante", 19m);
        var deleted = Guid.CreateVersion7();
        var order = Confirmed(Sent((alive.VariantId, 10m, 100m), (deleted, 5m, 100m)), (10m, 100m), (5m, 100m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal(alive.VariantId, Assert.Single(_links.Links).VariantId);
    }

    [Fact]
    public async Task TheSameVariantInTwoLinesTakesTheLastConfirmedCost()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var order = Confirmed(Sent((variant.VariantId, 4m, 100m), (variant.VariantId, 6m, 100m)), (4m, 105m), (6m, 130m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Equal(130m, Assert.Single(_links.Links).Cost?.UnitCost);
    }

    [Fact]
    public async Task AnOrderWithoutConfirmedLinesTouchesNothing()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var order = Confirmed(Sent((variant.VariantId, 4m, 100m)), (0m, 100m));

        await Recorder().RecordAsync(order, Later, Ct);

        Assert.Empty(_links.Links);
    }

    // El mismo registro corre en el camino manual: ConfirmPurchaseOrderHandler abre la transacción, registra y guarda una sola vez.
    [Fact]
    public async Task ConfirmingByHandRecordsTheCostInOneTransactionAndOneSave()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var orders = new FakePurchaseOrderRepository();
        var order = orders.Seed(Sent((variant.VariantId, 10m, 100m)));
        var unitOfWork = new FakePurchasesUnitOfWork();
        var suppliers = new FakeSupplierLookup();
        suppliers.Add(SupplierId, "Textiles Andinos");
        var context = new FakeExecutionContext(TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
        var handler = new ConfirmPurchaseOrderHandler(
            context,
            new FakeMembership(),
            new FakePurchasesClock(Later),
            orders,
            unitOfWork,
            new FakePurchasesAudit(),
            Recorder(),
            new PurchaseOrderComposer(context, suppliers, new FakeMemberDirectory(), new FakeReceivingModeReader(), _catalog, new FakeWholesaleCatalog()),
            new ConfirmPurchaseOrderValidator());

        await handler.HandleAsync(
            new ConfirmPurchaseOrderCommand(
                TenantId,
                order.Id.Value,
                order.Version,
                [new PurchaseOrderLineConfirmationInput(order.Lines[0].Id, 9m, 140m)]),
            Ct);

        var link = Assert.Single(_links.Links);
        Assert.Equal((140m, true), (link.Cost?.UnitCost, link.IsPreferred));
        Assert.Equal((1, 1), (unitOfWork.Saves, unitOfWork.Transactions));
    }
}
