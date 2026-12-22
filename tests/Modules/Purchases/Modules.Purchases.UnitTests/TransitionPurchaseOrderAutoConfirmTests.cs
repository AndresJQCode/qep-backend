using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Spec 2026-12-03: con el ajuste <c>AutoConfirmOnSend</c> encendido, enviar una orden externa la deja <c>Confirmed</c> en el
/// mismo guardado. Las vinculadas lo ignoran (las confirma el mayorista) y sin fila o con el ajuste apagado nada cambia.
/// </summary>
public sealed class TransitionPurchaseOrderAutoConfirmTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;

    private readonly FakeExecutionContext _context = new(TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly FakePurchasesSettingsRepository _settings = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakeCatalogLookup _catalog = new();

    public TransitionPurchaseOrderAutoConfirmTests()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TransitionPurchaseOrderHandler Handler() => new(
        _context,
        new FakeMembership(),
        new FakePurchasesClock(PurchaseOrderTestData.Now),
        _suppliers,
        _orders,
        _unitOfWork,
        _audit,
        new RecordingPurchaseOrderEvents(),
        new PurchaseOrderComposer(
            _context, _suppliers, new FakeMemberDirectory(), new FakeReceivingModeReader(), new FakeCatalogLookup(), new FakeWholesaleCatalog()),
        new FakeWholesaleOrderIntake(),
        new PurchaseOrderEmailDelivery(new FakePurchaseOrderEmail(), new FakePurchaseOrderDocumentBuilder(), _unitOfWork, _audit),
        new FakeReceivingModeReader(),
        _settings,
        _catalog,
        new SupplierCostRecorder(_links, _suppliers, _catalog, new SupplierProductPreference(_links)));

    private Task<PurchaseOrderDetailDto> Transition(PurchaseOrder order, PurchaseOrderAction action) =>
        Handler().HandleAsync(new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, action), Ct);

    private void SwitchOn() => _settings.Add(PurchasesSettings.Create(TenantId, true, PurchaseOrderTestData.Now));

    [Fact]
    public async Task SendWithTheSwitchOnConfirmsAnExternalOrderInOneSave()
    {
        SwitchOn();
        var order = _orders.Seed(PurchaseOrderTestData.Order());

        var detail = await Transition(order, PurchaseOrderAction.Send);

        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Equal("Confirmed", detail.Status);
        Assert.Equal(1, _unitOfWork.Saves);
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal(PurchasesAuditActions.Sent, audit.Action);
    }

    // Tarjeta 615, CA-3: el otro camino que confirma una orden externa. El costo confirmado va al vínculo en la misma transacción.
    [Fact]
    public async Task ConfirmingOnSendAlsoRecordsTheCost()
    {
        SwitchOn();
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var order = _orders.Seed(PurchaseOrderTestData.Order([PurchaseOrderTestData.Line(2m, 150m, variantId: variant.VariantId)]));

        await Transition(order, PurchaseOrderAction.Send);

        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        var link = Assert.Single(_links.Links);
        Assert.Equal((SupplierId: PurchaseOrderTestData.SupplierId, variant.VariantId, 150m, "COP", true), (link.SupplierId, link.VariantId!.Value, link.Cost!.UnitCost, link.Cost?.Currency, link.IsPreferred));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Transactions);
    }

    // Tarjeta 680, CA-1: el proveedor se vinculó con un mayorista después de crear la orden externa. Confirmar al enviar la confirma y
    // no le crea un vínculo externo (el POST de vínculos lo rechazaría con 422).
    [Fact]
    public async Task ConfirmingOnSendWithALinkedSupplierCreatesNoExternalLink()
    {
        SwitchOn();
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var order = _orders.Seed(PurchaseOrderTestData.Order([PurchaseOrderTestData.Line(2m, 150m, variantId: variant.VariantId)]));
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);

        await Transition(order, PurchaseOrderAction.Send);

        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Empty(_links.Links);
    }

    // Sin el ajuste, enviar no confirma ni toca los vínculos, y no abre transacción.
    [Fact]
    public async Task SendingWithoutTheSwitchRecordsNothing()
    {
        var variant = _catalog.Add("SEG-008", "Guante", 19m);
        var order = _orders.Seed(PurchaseOrderTestData.Order([PurchaseOrderTestData.Line(2m, 150m, variantId: variant.VariantId)]));

        await Transition(order, PurchaseOrderAction.Send);

        Assert.Equal(PurchaseOrderStatus.Sent, order.Status);
        Assert.Empty(_links.Links);
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [Fact]
    public async Task SendWithTheSwitchOnLeavesALinkedOrderSent()
    {
        SwitchOn();
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());

        await Transition(order, PurchaseOrderAction.Send);

        Assert.Equal(PurchaseOrderStatus.Sent, order.Status);
        Assert.False(order.ConfirmedWithChanges);
        Assert.DoesNotContain(order.History, entry => entry.Status == PurchaseOrderStatus.Confirmed);
    }

    [Fact]
    public async Task SendWithTheSwitchOffOrWithoutARowLeavesTheOrderSent()
    {
        var withoutRow = _orders.Seed(PurchaseOrderTestData.Order());
        await Transition(withoutRow, PurchaseOrderAction.Send);
        Assert.Equal(PurchaseOrderStatus.Sent, withoutRow.Status);

        _settings.Add(PurchasesSettings.Create(TenantId, false, PurchaseOrderTestData.Now));
        var withSwitchOff = _orders.Seed(PurchaseOrderTestData.Order());
        await Transition(withSwitchOff, PurchaseOrderAction.Send);
        Assert.Equal(PurchaseOrderStatus.Sent, withSwitchOff.Status);
    }

    [Fact]
    public async Task TurningTheSwitchOffLeavesAConfirmedOrderUntouched()
    {
        SwitchOn();
        var order = _orders.Seed(PurchaseOrderTestData.Order());
        await Transition(order, PurchaseOrderAction.Send);
        var version = order.Version;

        _settings.Rows[TenantId].SetAutoConfirmOnSend(false, PurchaseOrderTestData.Now.AddHours(1));
        var next = _orders.Seed(PurchaseOrderTestData.Order());
        await Transition(next, PurchaseOrderAction.Send);

        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Equal(version, order.Version);
        Assert.Equal(PurchaseOrderStatus.Sent, next.Status);
    }
}
