using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Mayorista fase 3 (Task 6): los casos de uso de una orden a un proveedor vinculado. El precio sale de la lista del mayorista
/// (D-9, D-11), enviar crea el pedido una vez y congela sus líneas (D-8), cancelar anula primero el pedido (D-12) y confirmar a
/// mano no existe (D-13).
/// </summary>
public sealed class LinkedPurchaseOrderHandlersTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid Wholesaler = PurchaseOrderTestData.SupplierTenantId;

    private readonly FakeExecutionContext _context = new(TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeWholesaleCatalog _wholesale = new();
    private readonly FakeWholesaleOrderIntake _intake = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly FakeMemberDirectory _members = new();
    private readonly FakeReceivingModeReader _receivingMode = new();
    private readonly RecordingPurchaseOrderEvents _events = new();

    public LinkedPurchaseOrderHandlersTests()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PurchaseOrderLineBuilder Builder() => new(_suppliers, _catalog, _wholesale);

    private PurchaseOrderComposer Composer() => new(_context, _suppliers, _members, _receivingMode, _catalog, _wholesale);

    private CreatePurchaseOrderHandler CreateHandler() => new(
        _context, new FakeMembership(), new FakePurchasesClock(PurchaseOrderTestData.Now), Builder(),
        new PurchaseOrderCreator(_context, new FakePurchaseOrderNumbers(), _orders, _audit), _unitOfWork, Composer(),
        new CreatePurchaseOrderValidator());

    private UpdatePurchaseOrderHandler UpdateHandler() => new(
        _context, new FakeMembership(), new FakePurchasesClock(PurchaseOrderTestData.Now), Builder(), _orders, _unitOfWork,
        _audit, Composer(), new UpdatePurchaseOrderValidator());

    private PreviewPurchaseOrderHandler PreviewHandler() => new(_context, Builder(), new PreviewPurchaseOrderValidator());

    private TransitionPurchaseOrderHandler TransitionHandler() => new(
        _context, new FakeMembership(), new FakePurchasesClock(PurchaseOrderTestData.Now), _suppliers, _orders, _unitOfWork,
        _audit, _events, Composer(), _intake,
        new PurchaseOrderEmailDelivery(new FakePurchaseOrderEmail(), new FakePurchaseOrderDocumentBuilder(), _unitOfWork, _audit),
        _receivingMode, new FakePurchasesSettingsRepository(), _catalog, CostRecorder());

    // Una orden vinculada nunca registra costo: lo confirma el mayorista y su costo sale de su lista.
    private SupplierCostRecorder CostRecorder() => new(_links, _suppliers, _catalog, new SupplierProductPreference(_links));

    private readonly FakeSupplierProductRepository _links = new();

    private DeletePurchaseOrderHandler DeleteHandler() => new(
        _context, new FakeMembership(), new FakePurchasesClock(PurchaseOrderTestData.Now), _orders, _unitOfWork, _audit, _intake);

    private ConfirmPurchaseOrderHandler ConfirmHandler() => new(
        _context, new FakeMembership(), new FakePurchasesClock(PurchaseOrderTestData.Now), _orders, _unitOfWork, _audit,
        CostRecorder(), Composer(), new ConfirmPurchaseOrderValidator());

    private static CreatePurchaseOrderCommand Create(params PurchaseOrderLineInput[] lines) =>
        new(TenantId, PurchaseOrderTestData.SupplierId, "COP", "Entregar en bodega", lines);

    // Tarjeta 613: recibir sólo con todas las líneas vinculadas.
    private PurchaseOrder SeedConfirmedLinked(int lines, int rejected = 0)
    {
        var order = PurchaseOrderTestData.SentLinkedOrder(
            [.. Enumerable.Range(1, lines).Select(index => PurchaseOrderTestData.LinkedLine(code: $"SKU-{index}"))]);
        order.ApplyWholesalerApproval(
            [.. order.Lines.Take(lines - rejected).Select(line => PurchaseOrderTestData.FinalOf(line))], PurchaseOrderTestData.Now);
        return _orders.Seed(order);
    }

    private Task<PurchaseOrderDetailDto> ReceiveAsync(PurchaseOrder order) =>
        TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Receive), Ct);

    [Fact]
    public async Task ReceivingWithUnlinkedLinesIs422AndNothingIsPublished()
    {
        var order = SeedConfirmedLinked(lines: 1);
        var version = order.Version;

        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => ReceiveAsync(order));

        Assert.Equal(PurchasesErrorCodes.LinesUnlinked, error.Code);
        Assert.Equal((PurchaseOrderStatus.Confirmed, version), (order.Status, order.Version));
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_events.Received);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task ReceivingALineWhoseProductWasDeletedIs422()
    {
        var order = SeedConfirmedLinked(lines: 1);
        order.LinkLineToCatalog(order.Lines[0].Id, Guid.CreateVersion7(), created: false);

        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => ReceiveAsync(order));

        Assert.Equal(PurchasesErrorCodes.LinesUnlinked, error.Code);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
    }

    [Fact]
    public async Task ReceivingWithOnlyARejectedLineUnlinkedWorks()
    {
        var order = SeedConfirmedLinked(lines: 2, rejected: 1);
        var own = _catalog.Add("NUEVO-1", "Producto propio", 19m);
        order.LinkLineToCatalog(order.Lines[0].Id, own.VariantId, created: false);

        var detail = await ReceiveAsync(order);

        Assert.Equal("Received", detail.Status);
        var published = Assert.Single(_events.Received);
        Assert.Equal([(Guid?)own.VariantId], published.lines.Select(line => line.variantId));
    }

    [Fact]
    public async Task ReceivingByWarehouseWinsOverUnlinkedLines()
    {
        _receivingMode.Enabled = true;
        var order = SeedConfirmedLinked(lines: 1);

        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => ReceiveAsync(order));

        Assert.Equal(PurchasesErrorCodes.ReceiveByWms, error.Code);
    }

    [Fact]
    public async Task CreateWithALinkedSupplierPricesFromTheWholesaleList()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);

        var detail = await CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(item.VariantId, 3m, 1m)), Ct);

        var order = Assert.Single(_orders.Orders);
        Assert.Equal((Wholesaler, "USD"), (order.SupplierTenantId!.Value, order.Currency));
        var line = Assert.Single(order.Lines);
        // El costo del cuerpo (1) se ignora: es la lista sin IVA (11900 @19 → 10000).
        Assert.Equal((10000m, 19m, (Guid?)null, item.VariantId), (line.UnitCost, line.TaxRatePercent, line.VariantId, line.SupplierVariantId!.Value));
        Assert.Equal((12500m, 4.8m, 11900m), (line.ListBasePrice!.Value, line.ListDiscountPercent!.Value, line.ListUnitPrice!.Value));
        Assert.Equal(("Linked", "USD"), (detail.Mode, detail.Currency));
        Assert.Equal(new PurchaseOrderListPriceDto(12500m, 4.8m, 11900m), Assert.Single(detail.Lines).ListPrice);
    }

    [Fact]
    public async Task CreateWithAnInvisibleVariantIs422NotVisible()
    {
        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() =>
            CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(Guid.CreateVersion7(), 1m, 1m)), Ct));

        Assert.Equal(PurchasesErrorCodes.ProductNotVisible, error.Code);
        Assert.Empty(_orders.Orders);
    }

    [Fact]
    public async Task CreateWithABlockedRelationshipIs403()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);
        _wholesale.Forbidden = true;

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(item.VariantId, 1m, null)), Ct));

        Assert.Equal(PurchasesErrorCodes.RelationshipInactive, error.Code);
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [Fact]
    public async Task PreviewOfALinkedOrderCarriesTheListPrice()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);

        var preview = await PreviewHandler().HandleAsync(
            new PreviewPurchaseOrderCommand(TenantId, PurchaseOrderTestData.SupplierId, "COP", null,
                [new PurchaseOrderLineInput(item.VariantId, 2m, null)]),
            Ct);

        Assert.Equal("USD", preview.Currency);
        var line = Assert.Single(preview.Lines);
        Assert.Equal((item.VariantId, 20000m), (line.VariantId, line.Subtotal));
        Assert.Equal(new PurchaseOrderListPriceDto(12500m, 4.8m, 11900m), line.ListPrice);
        Assert.Equal(new PurchaseOrderTotalsDto(20000m, 3800m, 23800m), preview.Totals);
    }

    // Spec 2026-12-17 R3.1: el armado de líneas (alta, edición y vista previa) calcula con la cuenta del pedido del mayorista, y
    // la vista previa pinta el mismo total que guarda el alta (D-19).
    [Fact]
    public async Task PreviewAndCreateOfALinkedOrderTotalLikeTheWholesalerOrder()
    {
        var item = _wholesale.Add("ACE-1", 10000m, 0m, 10000m, 19m);
        var expected = new PurchaseOrderTotalsDto(58823.53m, 11176.47m, 70000.00m);

        var preview = await PreviewHandler().HandleAsync(
            new PreviewPurchaseOrderCommand(TenantId, PurchaseOrderTestData.SupplierId, "COP", null,
                [new PurchaseOrderLineInput(item.VariantId, 7m, null)]),
            Ct);
        var created = await CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(item.VariantId, 7m, null)), Ct);

        Assert.Equal(expected, preview.Totals);
        Assert.Equal(58823.53m, Assert.Single(preview.Lines).Subtotal);
        Assert.Equal(expected, created.Totals);
        Assert.Equal(58823.53m, Assert.Single(created.Lines).Subtotal);
    }

    // R4: el detalle (y con él el PDF) trae el unitario con IVA y el total de la línea vinculada; la externa no los trae.
    [Fact]
    public async Task TheDetailOfALinkedLineCarriesItsVatIncludedPriceAndTotal()
    {
        var item = _wholesale.Add("ACE-1", 10000m, 0m, 10000m, 19m);

        var created = await CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(item.VariantId, 7m, null)), Ct);

        var line = Assert.Single(created.Lines);
        Assert.Equal((10000m, 70000m), (line.UnitPriceWithTax, line.Total));
    }

    // R3.2: al enviar, la orden adopta las líneas del pedido (con su precio con IVA) y calcula con la misma cuenta.
    [Fact]
    public async Task SendAdoptsTheOrderLinesAndTotalsLikeTheWholesalerOrder()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        _intake.Existing = new WholesaleIntakeResult(
            Guid.CreateVersion7(),
            "PED-0100",
            "USD",
            [
                new LinkedLineSnapshot(Guid.CreateVersion7(), Guid.CreateVersion7(), "A", "A", 7m, 8403.36m, 19m, 10000m, 0m, 10000m),
                new LinkedLineSnapshot(Guid.CreateVersion7(), Guid.CreateVersion7(), "B", "B", 3m, 8403.35m, 19m, 9999.99m, 0m, 9999.99m),
            ],
            AlreadyExisted: true);

        var detail = await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Send), Ct);

        Assert.Equal(new PurchaseOrderTotalsDto(84033.59m, 15966.38m, 99999.97m), detail.Totals);
        Assert.Equal(99999.97m, detail.RequestedTotal);
    }

    [Fact]
    public async Task AnExternalLineWithoutUnitCostFailsOnTheField()
    {
        var external = Guid.CreateVersion7();
        _suppliers.Add(external, "Textiles del Valle");
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);

        var error = await Assert.ThrowsAsync<ValidationException>(() => CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(TenantId, external, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 1m, null)]),
            Ct));

        Assert.Equal("Lines[0].UnitCost", Assert.Single(error.Errors).PropertyName);
    }

    [Fact]
    public async Task SendCallsTheIntakeOnceAndFreezesItsLines()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        var sourceLine = order.Lines[0];

        var detail = await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Send), Ct);

        var request = Assert.Single(_intake.Submitted);
        Assert.Equal((TenantId, Wholesaler, order.Id.Value, "OC-0007"), (request.BuyerTenantId, request.WholesalerTenantId, request.PurchaseOrderId, request.PurchaseOrderNumber));
        // M2: el adaptador compara la moneda del pedido con la de la orden; nunca la cambia en silencio.
        Assert.Equal("COP", request.Currency);
        Assert.Equal([(sourceLine.Id, sourceLine.SupplierVariantId!.Value, 2m)], request.Lines.Select(line => (line.PurchaseOrderLineId, line.VariantId, line.Quantity)));
        Assert.Equal(PurchaseOrderStatus.Sent, order.Status);
        Assert.Equal((_intake.OrderId, "PED-0042"), (order.LinkedOrderId!.Value, order.LinkedOrderNumber));
        Assert.Equal("PED-0042", detail.Linked!.OrderNumber);
        Assert.Equal(PurchasesAuditActions.Sent, Assert.Single(_audit.Entries).Action);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    // Review Focus 1 (D-8): el pedido ya existía (falla entre los dos commits). La orden adopta las líneas guardadas.
    [Fact]
    public async Task SendRetryAfterTheOrderExistsAdoptsTheOrderLines()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        var adopted = Guid.CreateVersion7();
        var variant = Guid.CreateVersion7();
        var existingOrderId = Guid.CreateVersion7();
        _intake.Existing = new WholesaleIntakeResult(
            existingOrderId,
            "PED-0099",
            "USD",
            [new LinkedLineSnapshot(adopted, variant, "OTRO-1", "Otro", 5m, 8000m, 19m, 10000m, 5m, 9520m)],
            AlreadyExisted: true);

        await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Send), Ct);

        Assert.Single(_intake.Submitted);
        Assert.Equal((existingOrderId, "PED-0099"), (order.LinkedOrderId!.Value, order.LinkedOrderNumber));
        var line = Assert.Single(order.Lines);
        Assert.Equal((adopted, variant, 5m, 8000m), (line.Id, line.SupplierVariantId!.Value, line.Quantity!.Value, line.UnitCost));
    }

    [Fact]
    public async Task CancelOfASentLinkedOrderCancelsTheWholesaleOrderFirst()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());

        await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Cancel), Ct);

        Assert.Equal(
            [(TenantId, Wholesaler, order.Id.Value, "OC-0007", (Guid?)PurchaseOrderTestData.LinkedOrderId)],
            _intake.Cancelled);
        Assert.Equal(PurchaseOrderStatus.Cancelled, order.Status);
    }

    // Revisión del bloque B, M1: si el envío creó el pedido y Compras no alcanzó a guardar, el borrador no sabe el id del
    // pedido. Cancelarlo le pide al mayorista anular el que haya salido de esta orden (por su clave), sin id.
    [Fact]
    public async Task CancelOfALinkedDraftAlsoCancelsAnOrderLeftByAFailedSend()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());

        await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Cancel), Ct);

        Assert.Equal([(TenantId, Wholesaler, order.Id.Value, "OC-0007", (Guid?)null)], _intake.Cancelled);
        Assert.Equal(PurchaseOrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public async Task DeleteOfALinkedDraftAlsoCancelsAnOrderLeftByAFailedSend()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());

        await DeleteHandler().HandleAsync(new DeletePurchaseOrderCommand(TenantId, order.Id.Value, order.Version), Ct);

        Assert.Equal([(TenantId, Wholesaler, order.Id.Value, "OC-0007", (Guid?)null)], _intake.Cancelled);
        Assert.Empty(_orders.Orders);
    }

    // El pedido huérfano ya lo aprobó el mayorista: el borrador no se borra (409) y se puede volver a enviar (D-8 lo adopta).
    [Fact]
    public async Task DeleteOfALinkedDraftWhoseOrderWasApprovedIs409AndKeepsTheDraft()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        _intake.CancelFailure = new ResourceConflictException(PurchasesErrorCodes.NotCancellable, "Approved.");

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            DeleteHandler().HandleAsync(new DeletePurchaseOrderCommand(TenantId, order.Id.Value, order.Version), Ct));

        Assert.Equal(PurchasesErrorCodes.NotCancellable, error.Code);
        Assert.Single(_orders.Orders);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Spec 2026-12-11 CA9: el mayorista ya cumplió; que el request se cancele después no impide guardar lo que ya pasó afuera.
    [Fact]
    public async Task SendingALinkedOrderSavesEvenIfTheRequestIsCancelledAfterTheWholesalerAccepted()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        using var cancelled = new CancellationTokenSource();
        _intake.OnAnswered = cancelled.Cancel;

        await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Send), cancelled.Token);

        Assert.Equal(PurchaseOrderStatus.Sent, order.Status);
        Assert.Equal(_intake.OrderId, order.LinkedOrderId!.Value);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task CancellingASentLinkedOrderSavesEvenIfTheRequestIsCancelledAfterTheWholesalerCancelled()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        using var cancelled = new CancellationTokenSource();
        _intake.OnAnswered = cancelled.Cancel;

        await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Cancel), cancelled.Token);

        Assert.Equal(PurchaseOrderStatus.Cancelled, order.Status);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task DeletingALinkedDraftSavesEvenIfTheRequestIsCancelledAfterTheWholesalerCancelled()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        using var cancelled = new CancellationTokenSource();
        _intake.OnAnswered = cancelled.Cancel;

        await DeleteHandler().HandleAsync(new DeletePurchaseOrderCommand(TenantId, order.Id.Value, order.Version), cancelled.Token);

        Assert.Empty(_orders.Orders);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task DeleteOfAnExternalDraftDoesNotTouchTheWholesaler()
    {
        var order = _orders.Seed(PurchaseOrderTestData.Order());

        await DeleteHandler().HandleAsync(new DeletePurchaseOrderCommand(TenantId, order.Id.Value, order.Version), Ct);

        Assert.Empty(_intake.Cancelled);
        Assert.Empty(_orders.Orders);
    }

    // Review Focus 2: el mayorista aprobó primero. El 409 deja la orden Sent con su versión hasta que llegue el evento.
    [Fact]
    public async Task CancelAfterApprovalIs409NotCancellable()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var version = order.Version;
        _intake.CancelFailure = new ResourceConflictException(PurchasesErrorCodes.NotCancellable, "Approved.");

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, version, PurchaseOrderAction.Cancel), Ct));

        Assert.Equal(PurchasesErrorCodes.NotCancellable, error.Code);
        Assert.Equal((PurchaseOrderStatus.Sent, version), (order.Status, order.Version));
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task ConfirmOfALinkedOrderIs409()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => ConfirmHandler().HandleAsync(
            new ConfirmPurchaseOrderCommand(
                TenantId, order.Id.Value, order.Version,
                order.Lines.Select(line => new PurchaseOrderLineConfirmationInput(line.Id, 1m, 1m)).ToList()),
            Ct));

        Assert.Equal(PurchasesErrorCodes.InvalidTransition, error.Code);
    }

    // D-10: el modo se fijó al guardar. Un borrador de fase 2 a un proveedor que hoy está vinculado sigue siendo externo.
    [Fact]
    public async Task APhaseTwoDraftToALinkedSupplierStaysExternal()
    {
        var order = _orders.Seed(PurchaseOrderTestData.Order());

        var detail = await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Send), Ct);

        Assert.Empty(_intake.Submitted);
        Assert.Equal(PurchaseOrderStatus.Sent, order.Status);
        Assert.Equal("External", detail.Mode);
        Assert.Null(detail.Linked);
    }

    // Spec 2026-11-19: con la lista oculta la vista previa no manda montos.
    private Task<PurchaseOrderPreviewDto> PreviewAsync(Guid supplierId, Guid variantId, decimal quantity) =>
        PreviewHandler().HandleAsync(
            new PreviewPurchaseOrderCommand(TenantId, supplierId, "COP", null, [new PurchaseOrderLineInput(variantId, quantity, null)]),
            Ct);

    [Fact]
    public async Task PreviewOfAHiddenPriceListHasNoAmounts()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);
        _wholesale.ShowPrices = false;

        var preview = await PreviewAsync(PurchaseOrderTestData.SupplierId, item.VariantId, 2m);

        Assert.False(preview.ShowPrices);
        Assert.Null(preview.Totals);
        var line = Assert.Single(preview.Lines);
        Assert.Equal((item.VariantId, "ACE-1", 19m), (line.VariantId, line.Code, line.TaxRatePercent));
        Assert.Null(line.Subtotal);
        Assert.Null(line.ListPrice);
        Assert.Equal("USD", preview.Currency);
    }

    [Fact]
    public async Task PreviewOfAVisiblePriceListKeepsItsAmounts()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);
        _wholesale.ShowPrices = true;

        var preview = await PreviewAsync(PurchaseOrderTestData.SupplierId, item.VariantId, 2m);

        Assert.True(preview.ShowPrices);
        Assert.Equal(new PurchaseOrderTotalsDto(20000m, 3800m, 23800m), preview.Totals);
        var line = Assert.Single(preview.Lines);
        Assert.Equal(20000m, line.Subtotal);
        Assert.Equal(new PurchaseOrderListPriceDto(12500m, 4.8m, 11900m), line.ListPrice);
    }

    [Fact]
    public async Task PreviewOfAnExternalSupplierIsNotMasked()
    {
        var external = Guid.CreateVersion7();
        _suppliers.Add(external, "Textiles del Valle");
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);
        _wholesale.ShowPrices = false; // el flag es del mayorista: no aplica a una orden externa.

        var preview = await PreviewHandler().HandleAsync(
            new PreviewPurchaseOrderCommand(TenantId, external, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 2m, 1000m)]),
            Ct);

        Assert.True(preview.ShowPrices);
        Assert.Equal(2000m, Assert.Single(preview.Lines).Subtotal);
        Assert.Equal(new PurchaseOrderTotalsDto(2000m, 380m, 2380m), preview.Totals);
    }

    // Spec 2026-11-19 (revisada): con la lista oculta la orden nace sin montos, y el dominio es el único que los descarta.
    [Fact]
    public async Task CreateWithAHiddenPriceListSavesLinesWithoutAmounts()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);
        _wholesale.ShowPrices = false;

        var detail = await CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(item.VariantId, 3m, null)), Ct);

        var line = Assert.Single(Assert.Single(_orders.Orders).Lines);
        Assert.Equal(3m, line.Quantity);
        Assert.Equal((null, null, null, null), (line.UnitCost, line.ListBasePrice, line.ListDiscountPercent, line.ListUnitPrice));
        Assert.False(detail.ShowPrices);
        Assert.Null(detail.Totals);
        Assert.Null(detail.RequestedTotal);
        var dto = Assert.Single(detail.Lines);
        Assert.Equal((null, null, null), (dto.UnitCost, dto.Subtotal, dto.ListPrice));
        Assert.Equal(("ACE-1", 3m, 19m), (dto.Code, dto.Quantity, dto.TaxRatePercent));
    }

    [Fact]
    public async Task CreateWithAVisiblePriceListKeepsAmountsAndSaysSo()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);

        var detail = await CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(item.VariantId, 3m, null)), Ct);

        Assert.True(detail.ShowPrices);
        Assert.Equal(new PurchaseOrderTotalsDto(30000m, 5700m, 35700m), detail.Totals);
        Assert.Equal(35700m, detail.RequestedTotal);
    }

    [Fact]
    public async Task UpdateRebuildsTheLinesWithTheLiveFlag()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);
        var created = await CreateHandler().HandleAsync(Create(new PurchaseOrderLineInput(item.VariantId, 3m, null)), Ct);
        var order = Assert.Single(_orders.Orders);
        Assert.NotNull(order.Lines[0].UnitCost);
        _wholesale.ShowPrices = false;

        var hidden = await UpdateHandler().HandleAsync(
            new UpdatePurchaseOrderCommand(
                TenantId, order.Id.Value, created.Version, PurchaseOrderTestData.SupplierId, "COP", null,
                [new PurchaseOrderLineInput(item.VariantId, 4m, null)]),
            Ct);

        Assert.False(hidden.ShowPrices);
        Assert.Null(Assert.Single(order.Lines).UnitCost);
        Assert.Null(hidden.Totals);

        _wholesale.ShowPrices = true;
        var visible = await UpdateHandler().HandleAsync(
            new UpdatePurchaseOrderCommand(
                TenantId, order.Id.Value, hidden.Version, PurchaseOrderTestData.SupplierId, "COP", null,
                [new PurchaseOrderLineInput(item.VariantId, 4m, null)]),
            Ct);

        Assert.True(visible.ShowPrices);
        Assert.Equal(10000m, Assert.Single(order.Lines).UnitCost);
        Assert.Equal(new PurchaseOrderTotalsDto(40000m, 7600m, 47600m), visible.Totals);
    }

    [Fact]
    public async Task SendWithAHiddenListAdoptsTheOrderLinesWithoutAmountsEvenIfTheDraftHadThem()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        _intake.ShowPrices = false;

        var detail = await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Send), Ct);

        var line = Assert.Single(order.Lines);
        Assert.Equal((null, null, null, null), (line.UnitCost, line.ListBasePrice, line.ListDiscountPercent, line.ListUnitPrice));
        Assert.Equal(2m, line.Quantity);
        Assert.False(detail.ShowPrices);
        Assert.Null(detail.Totals);
        Assert.Null(Assert.Single(detail.Lines).UnitCost);
    }

    [Fact]
    public async Task SendWithAVisibleListGivesAPricelessDraftItsAmounts()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder(withPrices: false));
        _intake.ShowPrices = true;

        var detail = await TransitionHandler().HandleAsync(
            new TransitionPurchaseOrderCommand(TenantId, order.Id.Value, order.Version, PurchaseOrderAction.Send), Ct);

        Assert.Equal(10000m, Assert.Single(order.Lines).UnitCost);
        Assert.True(detail.ShowPrices);
        Assert.NotNull(detail.Totals);
    }
}
