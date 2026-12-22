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
        new FakeCatalogLookup());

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
