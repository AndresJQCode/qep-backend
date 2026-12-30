using Microsoft.Extensions.Logging.Abstractions;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Mayorista fase 3 (Task 6): lo que hace en el comprador el evento de aprobación o de anulación del mayorista. Un evento que no
/// calza se ignora (D-20), uno que llega antes de que la orden quede enviada se reintenta (X8b), y crear productos nunca frena la
/// confirmación (X2).
/// </summary>
public sealed class WholesaleOrderEventApplierTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid Wholesaler = PurchaseOrderTestData.SupplierTenantId;
    private static readonly DateTimeOffset Later = PurchaseOrderTestData.Now.AddHours(3);

    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakePurchasesCatalogWriter _writer = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesProductImages _images = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeWholesaleCatalog _wholesale = new();
    private readonly RecordingPurchaseOrderEvents _events = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WholesaleOrderEventApplier Applier() =>
        new(
            _orders,
            _writer,
            new CreatedProductImageCopier(_images, _wholesale, NullLogger<CreatedProductImageCopier>.Instance),
            _links,
            _catalog,
            new OwnCodeSuggester(_catalog, _links),
            new SupplierProductPreference(_links),
            _audit,
            _events,
            _unitOfWork,
            NullLogger<WholesaleOrderEventApplier>.Instance);

    // Un vínculo pendiente para esa línea: el producto propio se crea con ese nombre y código al confirmar.
    private SupplierProduct SeedPending(PurchaseOrder order, PurchaseOrderLine line, string code) =>
        _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, line.SupplierVariantId!.Value, line.Code, "Producto " + code, code, Later));

    // Tarjeta 611 (CA-1, CA-2, CA-6): el vínculo del producto del proveedor manda sobre el código al confirmar.
    [Fact]
    public async Task ALinkedLineUsesItsOwnVariantEvenIfAnotherHasTheSameCode()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        var own = _catalog.Add("SKU-9", "Guante propio", 19m);
        var sameCode = _catalog.Add("SKU-1", "Otro con el mismo código", 19m);
        _writer.Existing["SKU-1"] = sameCode.VariantId;
        _links.Seed(SupplierProduct.LinkedTo(TenantId, order.SupplierId, line.SupplierVariantId!.Value, "SKU-1", own.VariantId, Later));
        var applier = Applier();

        await applier.ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);
        await applier.CopyPendingImagesAsync(Later, Ct);

        Assert.Equal((own.VariantId, false), (line.VariantId!.Value, line.CreatedInCatalog));
        Assert.Empty(_writer.CreateCalls);
        Assert.Empty(_images.Copies);
    }

    // Tarjeta 613 (CA-1): sin vínculo la línea queda por vincular, aunque un producto propio tenga su código.
    [Fact]
    public async Task AnUnlinkedLineStaysUnlinkedEvenIfAnOwnProductHasItsCode()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        var sameCode = _catalog.Add("SKU-1", "Otro con el mismo código", 19m);
        _writer.Existing["SKU-1"] = sameCode.VariantId;

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Equal((null, false), (line.VariantId, line.CreatedInCatalog));
        Assert.Empty(_writer.CreateCalls);
        Assert.Empty(_links.Links);
        Assert.Empty(_images.Copies);
    }

    [Fact]
    public async Task ALineAddedByTheWholesalerStaysUnlinked()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var added = new WholesaleApprovedLine(null, Guid.CreateVersion7(), "NEW-1", "Agregado", 1m, 1190m, 19m);

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m), added), Later, Ct);

        var addedLine = order.Lines.Single(line => line.Status == PurchaseOrderLineStatus.Added);
        Assert.Null(addedLine.VariantId);
        Assert.Empty(_writer.CreateCalls);
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task AnOrphanLinkLeavesTheLineUnlinked()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        var deleted = Guid.CreateVersion7();
        var orphan = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, order.SupplierId, line.SupplierVariantId!.Value, "SKU-1", deleted, Later));

        await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.Null(line.VariantId);
        Assert.Equal(deleted, orphan.VariantId);
        Assert.Empty(_writer.CreateCalls);
    }

    [Fact]
    public async Task APendingLinkCreatesTheProductWithTheChosenNameAndCodeAndCompletesTheLink()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        var link = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, line.SupplierVariantId!.Value, "SKU-1", "Guante nitrilo M", "001-2", Later));
        _wholesale.ShowPhotoOf(line);
        var applier = Applier();

        await applier.ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);
        await applier.CopyPendingImagesAsync(Later, Ct);

        Assert.Equal([("001-2", "Guante nitrilo M", "COP", (decimal?)10000m)], _writer.CreateCalls);
        var created = _writer.Existing["001-2"];
        Assert.Equal((created, true), (line.VariantId!.Value, line.CreatedInCatalog));
        Assert.Equal((created, false, (string?)null, (string?)null), (link.VariantId!.Value, link.IsPending, link.NewProductName, link.NewProductCode));
        var copy = Assert.Single(_images.Copies);
        Assert.Equal(
            (TenantId, Wholesaler, line.SupplierVariantId.Value, created),
            (copy.BuyerTenantId, copy.SupplierTenantId, copy.SupplierVariantId, copy.ProductId));
    }

    // Tarjeta 615, CA-2: al completar un vínculo pendiente, la variante nueva es del primer vínculo y éste queda preferido.
    [Fact]
    public async Task CompletingAPendingLinkMakesItPreferred()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        var link = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, line.SupplierVariantId!.Value, "SKU-1", "Guante nitrilo M", "001-2", Later));

        await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.False(link.IsPending);
        Assert.True(link.IsPreferred);
    }

    [Fact]
    public async Task ARejectedLineDoesNotCreateItsPendingProduct()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "SKU-1"), PurchaseOrderTestData.LinkedLine(code: "SKU-2")]));
        var rejected = order.Lines[1];
        var link = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, rejected.SupplierVariantId!.Value, "SKU-2", "Nunca nace", "NUEVO-2", Later));

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        Assert.Equal(PurchaseOrderLineStatus.Rejected, rejected.Status);
        Assert.Null(rejected.VariantId);
        Assert.DoesNotContain(_writer.CreateCalls, call => call.Code == "NUEVO-2");
        Assert.True(link.IsPending);
    }

    [Fact]
    public async Task AChosenCodeTakenMeanwhileGetsAFreeOne()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        _catalog.Add("001", "Quien lo tomó", 19m);
        _writer.Existing["001"] = Guid.CreateVersion7();
        var link = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, line.SupplierVariantId!.Value, "001", "Guante nitrilo M", "001", Later));

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(["001", "001-2"], _writer.CreateCalls.Select(call => call.Code));
        Assert.Equal((_writer.Existing["001-2"], true), (line.VariantId!.Value, line.CreatedInCatalog));
        Assert.Equal(line.VariantId, link.VariantId);
    }

    [Fact]
    public async Task ASecondFailureLeavesTheLineWithoutVariantAndConfirmsAnyway()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        _catalog.Add("001", "Quien lo tomó", 19m);
        _writer.Existing["001"] = Guid.CreateVersion7();
        _writer.Existing["001-2"] = Guid.CreateVersion7();
        var link = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, line.SupplierVariantId!.Value, "001", "Guante nitrilo M", "001", Later));

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Equal(["001", "001-2"], _writer.CreateCalls.Select(call => call.Code));
        Assert.Null(line.VariantId);
        Assert.True(link.IsPending);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnotherFailureCreatingAPendingProductIsNotRetriedAndConfirmsAnyway()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        _writer.Failing.Add("001");
        var link = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, line.SupplierVariantId!.Value, "001", "Guante nitrilo M", "001", Later));

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(["001"], _writer.CreateCalls.Select(call => call.Code));
        Assert.Null(line.VariantId);
        Assert.True(link.IsPending);
    }

    // Mayorista imagen del producto (spec 2026-11-21): la foto se copia después del commit, sólo a lo que Compras creó.
    [Fact]
    public async Task TheImageOfACreatedProductIsCopiedAfterTheApprovalIsApplied()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        SeedPending(order, line, "NEW-SKU");
        _wholesale.ShowPhotoOf(line);
        var applier = Applier();

        await applier.ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);
        Assert.Empty(_images.Copies);

        await applier.CopyPendingImagesAsync(Later, Ct);

        var copy = Assert.Single(_images.Copies);
        Assert.Equal(
            (TenantId, Wholesaler, line.SupplierVariantId!.Value, _writer.Existing["NEW-SKU"]),
            (copy.BuyerTenantId, copy.SupplierTenantId, copy.SupplierVariantId, copy.ProductId));
    }

    // Una foto que el comprador ya no puede ver (relación bloqueada, producto oculto) no se copia, y la orden se confirma igual.
    [Fact]
    public async Task APhotoTheBuyerCanNoLongerSeeIsNotCopiedAndTheOrderIsConfirmed()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        SeedPending(order, line, "NEW-SKU");
        var applier = Applier();

        var outcome = await applier.ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);
        await applier.CopyPendingImagesAsync(Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Equal(_writer.Existing["NEW-SKU"], line.VariantId);
        Assert.Empty(_images.Copies);
    }

    // Sin poder saber si la foto es visible no se copia, y la lectura que falla nunca frena la confirmación.
    [Fact]
    public async Task AFailedVisibilityCheckSkipsThePhotoAndNeverThrows()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        SeedPending(order, line, "NEW-SKU");
        _wholesale.ShowPhotoOf(line);
        _wholesale.ImagesFailure = new InvalidOperationException("The database is down.");
        var applier = Applier();

        await applier.ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);
        await applier.CopyPendingImagesAsync(Later, Ct);

        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Empty(_images.Copies);
    }

    [Fact]
    public async Task AFailingImageCopyNeverThrowsAndTheOtherCopiesStillRun()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "SKU-1"), PurchaseOrderTestData.LinkedLine(code: "SKU-2")]));
        SeedPending(order, order.Lines[0], "NEW-1");
        SeedPending(order, order.Lines[1], "NEW-2");
        _wholesale.ShowPhotoOf(order.Lines[0]);
        _wholesale.ShowPhotoOf(order.Lines[1]);
        _images.Fails = true;
        var applier = Applier();

        await applier.ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m), Final(order.Lines[1], 1m)), Later, Ct);
        await applier.CopyPendingImagesAsync(Later, Ct);

        Assert.Equal(2, _images.Copies.Count);
    }

    [Fact]
    public async Task ARepeatedApprovalLeavesNoImageToCopy()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        SeedPending(order, order.Lines[0], "NEW-SKU");
        _wholesale.ShowPhotoOf(order.Lines[0]);
        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        var repeated = Applier();
        await repeated.ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);
        await repeated.CopyPendingImagesAsync(Later, Ct);

        Assert.Empty(_images.Copies);
    }

    // Tarjeta 943 (CA-1): la confirmación se publica con lo que la campana necesita, en el tenant de quien creó la orden.
    [Fact]
    public async Task AnApprovalPublishesTheConfirmationToTheCreatorsTenant()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        var published = Assert.Single(_events.WholesaleConfirmed);
        Assert.Equal(
            new PurchaseOrderWholesaleConfirmedEvent(
                TenantId, order.Id.Value, "OC-0007", PurchaseOrderTestData.SupplierId, PurchaseOrderTestData.MemberId, false, Later),
            published);
    }

    // Tarjeta 943 (CA-3): cambiada, quitada o agregada; las demás líneas van iguales.
    [Theory]
    [InlineData("same", false)]
    [InlineData("quantity", true)]
    [InlineData("price", true)]
    [InlineData("removed", true)]
    [InlineData("added", true)]
    public async Task TheConfirmationSaysWhetherAnyLineChanged(string change, bool withChanges)
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "SKU-1"), PurchaseOrderTestData.LinkedLine(code: "SKU-2")]));
        var first = order.Lines[0];
        var second = order.Lines[1];
        WholesaleApprovedLine[] lines = change switch
        {
            "same" => [Final(first, 2m), Final(second, 2m)],
            "quantity" => [Final(first, 1m), Final(second, 2m)],
            "price" => [Final(first, 2m, 9999.99m), Final(second, 2m)],
            "removed" => [Final(first, 2m)],
            "added" =>
                [Final(first, 2m), Final(second, 2m), new(null, Guid.CreateVersion7(), "NEW-1", "Agregado", 1m, 1190m, 19m)],
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };

        await Applier().ApplyApprovedAsync(Approval(order, lines), Later, Ct);

        Assert.Equal(withChanges, Assert.Single(_events.WholesaleConfirmed).withChanges);
    }

    // Tarjeta 954 (CA-1): con IVA de 19 %, 100,00 y 99,99 dan el mismo costo redondeado (84,03); la línea igual cambió.
    [Fact]
    public async Task AOneCentPriceChangeConfirmsTheOrderWithChanges()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
        [
            PurchaseOrderTestData.LinkedLine(quantity: 2m, unitCost: 84.03m, code: "SKU-1", unitPrice: 100m),
            PurchaseOrderTestData.LinkedLine(quantity: 2m, unitCost: 84.03m, code: "SKU-2", unitPrice: 100m),
        ]));
        var first = order.Lines[0];
        var second = order.Lines[1];

        await Applier().ApplyApprovedAsync(
            Approval(order, Final(first, 2m, 99.99m) with { ChangeReason = "Ajuste de lista" }, Final(second, 2m, 100m)),
            Later,
            Ct);

        Assert.Equal((PurchaseOrderLineStatus.Changed, "Ajuste de lista"), (first.Status, first.ChangeReason));
        Assert.Equal(PurchaseOrderLineStatus.Unchanged, second.Status);
        Assert.Equal((84.03m, 84.03m), (first.ConfirmedUnitCost, second.ConfirmedUnitCost));
        Assert.True(order.ConfirmedWithChanges);
        Assert.True(Assert.Single(_events.WholesaleConfirmed).withChanges);
    }

    [Fact]
    public async Task ARepeatedApprovalPublishesNothingElse()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);
        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        Assert.Single(_events.WholesaleConfirmed);
    }

    // Tarjeta 943 (CA-2): lo que se ignora o se reintenta no confirma, así que no avisa.
    [Fact]
    public async Task AnIgnoredOrRetriedApprovalPublishesNothing()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var cancelled = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        cancelled.Cancel(PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now);
        var draft = _orders.Seed(PurchaseOrderTestData.LinkedOrder());
        var line = Final(order.Lines[0], 2m);

        await Applier().ApplyApprovedAsync(Approval(order, line) with { Currency = "USD" }, Later, Ct);
        await Applier().ApplyApprovedAsync(Approval(order, line) with { OrderId = Guid.CreateVersion7() }, Later, Ct);
        await Applier().ApplyApprovedAsync(Approval(order, line) with { WholesalerTenantId = Guid.CreateVersion7() }, Later, Ct);
        await Applier().ApplyApprovedAsync(Approval(cancelled, Final(cancelled.Lines[0], 2m)), Later, Ct);
        var retried = await Applier().ApplyApprovedAsync(Approval(draft, Final(draft.Lines[0], 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.RetryLater, retried);
        Assert.Empty(_events.WholesaleConfirmed);
    }

    [Fact]
    public async Task ACancellationPublishesNoConfirmation()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());

        var outcome = await Applier().ApplyCancelledAsync(Cancellation(order), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Empty(_events.WholesaleConfirmed);
    }

    // Tarjeta 943 con el ruling X2: la orden queda confirmada aunque el producto no se cree, así que avisa.
    [Fact]
    public async Task AFailedProductCreationStillPublishesTheConfirmation()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        SeedPending(order, order.Lines[0], "001");
        _writer.Failing.Add("001");

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Single(_events.WholesaleConfirmed);
    }

    private static WholesaleApprovedLine Final(PurchaseOrderLine line, decimal quantity, decimal unitPrice = 11900m) =>
        new(line.Id, line.SupplierVariantId!.Value, line.Code, line.Name, quantity, unitPrice, line.TaxRatePercent);

    private static WholesaleApproval Approval(PurchaseOrder order, params WholesaleApprovedLine[] lines) =>
        new(Wholesaler, PurchaseOrderTestData.LinkedOrderId, TenantId, order.Id.Value, lines);

    // Spec 2026-12-17 rama 1 (R2): la aprobación trae la foto de los totales del pedido del mayorista.
    private static WholesaleApproval Approval(PurchaseOrder order, WholesalerApprovalHeader header, params WholesaleApprovedLine[] lines) =>
        new(Wholesaler, PurchaseOrderTestData.LinkedOrderId, TenantId, order.Id.Value, lines, null, header);

    private static WholesaleCancellation Cancellation(PurchaseOrder order) =>
        new(Wholesaler, PurchaseOrderTestData.LinkedOrderId, TenantId, order.Id.Value);

    [Fact]
    public async Task ApprovalConfirmsAndCreatesMissingProducts()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];
        SeedPending(order, line, "NEW-SKU");

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Equal((2m, 10000m), (line.ConfirmedQuantity!.Value, line.ConfirmedUnitCost!.Value));
        Assert.Equal([("NEW-SKU", "Producto NEW-SKU", "COP", (decimal?)10000m)], _writer.CreateCalls);
        Assert.Equal((_writer.Existing["NEW-SKU"], true), (line.VariantId!.Value, line.CreatedInCatalog));
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal((PurchasesAuditActions.Confirmed, Guid.Empty), (audit.Action, audit.ActorId));
        Assert.Equal(["wholesaler"], audit.ChangedFields);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    // Spec 2026-11-19 (D-10, D-18): una orden sin precio recibe los costos con la aprobación y crea el producto con ese costo.
    [Fact]
    public async Task ApprovingAPricelessOrderGivesItPricesAndCreatesTheProductWithTheConfirmedCost()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentPricelessOrder());
        var line = order.Lines[0];
        SeedPending(order, line, "NEW-SKU");
        Assert.False(order.HasPrices);

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, Final(line, 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.True(order.HasPrices);
        Assert.Null(line.UnitCost);
        Assert.Equal((2m, 10000m), (line.ConfirmedQuantity!.Value, line.ConfirmedUnitCost!.Value));
        Assert.Equal([("NEW-SKU", "Producto NEW-SKU", "COP", (decimal?)10000m)], _writer.CreateCalls);
        Assert.Equal(PurchaseOrderLineStatus.Unchanged, line.Status);
        Assert.False(order.ConfirmedWithChanges);
        Assert.Null(order.RequestedTotals());
        Assert.Equal(new PurchaseOrderTotals(20000m, 3800m, 23800m), order.Totals());
    }

    // Spec 2026-12-17 R3.3: la aprobación trae el precio con IVA y la línea confirmada calcula con la cuenta del pedido del
    // mayorista, también si el mayorista cambió el precio, si la orden nació sin precio o si la línea la agregó él.
    [Fact]
    public async Task AnApprovalWithAChangedPriceTotalsLikeTheWholesalerOrder()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(quantity: 3m, unitCost: 8403.36m, unitPrice: 10000m)]));

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 3m, 9999.99m)), Later, Ct);

        var line = order.Lines[0];
        Assert.Equal(PurchaseOrderLineStatus.Changed, line.Status);
        Assert.Equal(8403.35m, line.ConfirmedUnitCost);
        Assert.Equal(new PurchaseOrderTotals(25210.06m, 4789.91m, 29999.97m), order.Totals());
    }

    [Fact]
    public async Task ApprovingAPricelessOrderTotalsLikeTheWholesalerOrder()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentPricelessOrder([PurchaseOrderTestData.LinkedLine(quantity: 7m)]));

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 7m, 10000m)), Later, Ct);

        Assert.Equal(new PurchaseOrderTotals(58823.53m, 11176.47m, 70000.00m), order.Totals());
    }

    [Fact]
    public async Task ALineAddedByTheWholesalerTotalsLikeTheWholesalerOrder()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(quantity: 7m, unitCost: 8403.36m, unitPrice: 10000m)]));
        var added = new WholesaleApprovedLine(null, Guid.CreateVersion7(), "NEW-1", "Nuevo", 11m, 1234.57m, 19m);

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 7m, 10000m), added), Later, Ct);

        var addedLine = order.Lines.Single(line => line.Status == PurchaseOrderLineStatus.Added);
        Assert.Equal((11411.99m, 2168.28m), (addedLine.Subtotal!.Value, addedLine.Tax!.Value));
        var totals = order.Totals()!;
        Assert.Equal(new PurchaseOrderTotals(70235.52m, 13344.75m, 83580.27m), totals);
        Assert.Equal(totals.Total, totals.Subtotal + totals.Tax);
    }

    [Fact]
    public async Task RejectedLinesDoNotTouchTheCatalog()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "SKU-1"), PurchaseOrderTestData.LinkedLine(code: "SKU-2")]));
        SeedPending(order, order.Lines[0], "NEW-1");
        SeedPending(order, order.Lines[1], "NEW-2");

        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        var rejected = order.Lines.Single(line => line.Code == "SKU-2");
        Assert.Equal(PurchaseOrderLineStatus.Rejected, rejected.Status);
        Assert.Null(rejected.VariantId);
        Assert.Equal(["NEW-1"], _writer.CreateCalls.Select(call => call.Code));
    }

    // Review Focus 3: el evento repetido no crea otro producto ni cambia nada.
    [Fact]
    public async Task RedeliveredApprovalCreatesProductsOnce()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        SeedPending(order, order.Lines[0], "NEW-SKU");
        var approval = Approval(order, Final(order.Lines[0], 2m));
        await Applier().ApplyApprovedAsync(approval, Later, Ct);
        var version = order.Version;

        var outcome = await Applier().ApplyApprovedAsync(approval, Later.AddMinutes(1), Ct);

        Assert.Equal(WholesaleEventOutcome.Ignored, outcome);
        Assert.Single(_writer.CreateCalls);
        Assert.Equal(version, order.Version);
        Assert.Single(_audit.Entries);
    }

    // D-20: otro pedido, otro mayorista u otra orden: nada cambia y el evento se da por atendido.
    [Fact]
    public async Task AnEventForAnotherOrderIsIgnored()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var line = order.Lines[0];

        var otherOrder = await Applier().ApplyApprovedAsync(
            Approval(order, Final(line, 2m)) with { OrderId = Guid.CreateVersion7() }, Later, Ct);
        var otherWholesaler = await Applier().ApplyApprovedAsync(
            Approval(order, Final(line, 2m)) with { WholesalerTenantId = Guid.CreateVersion7() }, Later, Ct);
        var otherBuyer = await Applier().ApplyApprovedAsync(
            Approval(order, Final(line, 2m)) with { BuyerTenantId = Guid.CreateVersion7() }, Later, Ct);
        var otherCancellation = await Applier().ApplyCancelledAsync(
            Cancellation(order) with { OrderId = Guid.CreateVersion7() }, Later, Ct);

        Assert.All([otherOrder, otherWholesaler, otherBuyer, otherCancellation], outcome => Assert.Equal(WholesaleEventOutcome.Ignored, outcome));
        Assert.Equal(PurchaseOrderStatus.Sent, order.Status);
        Assert.Empty(_writer.CreateCalls);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Ruling X8b: la aprobación que encuentra la orden todavía en borrador (la ventana entre los dos commits del envío, D-8)
    // no se descarta: se reintenta hasta que la orden quede enviada.
    [Fact]
    public async Task AnEventOnADraftOrderIsRetriedLater()
    {
        var order = _orders.Seed(PurchaseOrderTestData.LinkedOrder());

        var approved = await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);
        var cancelled = await Applier().ApplyCancelledAsync(Cancellation(order), Later, Ct);

        Assert.Equal((WholesaleEventOutcome.RetryLater, WholesaleEventOutcome.RetryLater), (approved, cancelled));
        Assert.Equal(PurchaseOrderStatus.Draft, order.Status);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task CancellationOfAConfirmedOrderCancelsIt()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        var outcome = await Applier().ApplyCancelledAsync(Cancellation(order), Later.AddHours(1), Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Cancelled, order.Status);
        var audit = _audit.Entries[^1];
        Assert.Equal((PurchasesAuditActions.Cancelled, Guid.Empty), (audit.Action, audit.ActorId));
        Assert.Equal(["wholesaler"], audit.ChangedFields);
    }

    // El distribuidor ya canceló su orden y el evento de vuelta (byBuyer) la encuentra cancelada: no hay nada que hacer.
    [Fact]
    public async Task CancellationOfAnAlreadyCancelledOrderIsIgnored()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        order.Cancel(PurchaseOrderTestData.MemberId, Later);

        var outcome = await Applier().ApplyCancelledAsync(Cancellation(order), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Ignored, outcome);
        Assert.Empty(_audit.Entries);
    }

    // Ruling X2: un alta que falla (índice único en carrera, nombre o código largo) deja esa línea sin variante, y la orden
    // igual queda confirmada: el evento nunca bloquea el inbox.
    [Fact]
    public async Task AFailedProductCreationLeavesTheLineUnlinkedAndStillConfirms()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "SKU-1"), PurchaseOrderTestData.LinkedLine(code: "SKU-2")]));
        SeedPending(order, order.Lines[0], "NEW-1");
        SeedPending(order, order.Lines[1], "NEW-2");
        _writer.Failing.Add("NEW-1");

        var outcome = await Applier().ApplyApprovedAsync(
            Approval(order, Final(order.Lines[0], 2m), Final(order.Lines[1], 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Null(order.Lines.Single(line => line.Code == "SKU-1").VariantId);
        Assert.NotNull(order.Lines.Single(line => line.Code == "SKU-2").VariantId);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    // Revisión del bloque B, M2: un pedido en otra moneda que la orden no se aplica nunca en silencio; reintentar no lo arregla.
    [Fact]
    public async Task AnApprovalInAnotherCurrencyIsIgnoredAndChangesNothing()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var version = order.Version;

        var outcome = await Applier().ApplyApprovedAsync(
            Approval(order, Final(order.Lines[0], 2m)) with { Currency = "USD" }, Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Ignored, outcome);
        Assert.Equal((PurchaseOrderStatus.Sent, version), (order.Status, order.Version));
        Assert.Empty(_writer.CreateCalls);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnApprovalInTheSameCurrencyIgnoringCaseApplies()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());

        var outcome = await Applier().ApplyApprovedAsync(
            Approval(order, Final(order.Lines[0], 2m)) with { Currency = "cop" }, Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
    }

    // Spec 2026-12-17 rama 1 (R1/R2): la foto de envío, excedente de IVA y retenciones que trae la aprobación se
    // guarda en la orden, con su desglose.
    [Fact]
    public async Task AnApprovalSavesTheFreightVatSurplusAndWithholdingPhoto()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var header = new WholesalerApprovalHeader(
            8403.36m, 1596.64m, false, 1470.59m,
            [new WholesalerWithholding("Retefuente", 2.5m, 58823.53m, 1470.59m)]);

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, header, Final(order.Lines[0], 7m, 10000m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(8403.36m, order.FreightSubtotal);
        Assert.Equal(1596.64m, order.FreightTaxAmount);
        Assert.False(order.VatSurplus);
        Assert.Equal(1470.59m, order.RetentionAmount);
        var withholding = Assert.Single(order.Withholdings);
        Assert.Equal(("Retefuente", 2.5m, 58823.53m, 1470.59m), (withholding.Name, withholding.TaxRatePercent, withholding.Base, withholding.Amount));
    }

    // R6: una aprobación sin la foto (evento publicado antes del cambio) deja envío y retenciones en 0.
    [Fact]
    public async Task AnApprovalWithoutThePhotoLeavesFreightAndRetentionsAtZero()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());

        var outcome = await Applier().ApplyApprovedAsync(Approval(order, Final(order.Lines[0], 2m)), Later, Ct);

        Assert.Equal(WholesaleEventOutcome.Applied, outcome);
        Assert.Equal(0m, order.FreightSubtotal);
        Assert.Equal(0m, order.FreightTaxAmount);
        Assert.False(order.VatSurplus);
        Assert.Equal(0m, order.RetentionAmount);
        Assert.Empty(order.Withholdings);
    }

    [Fact]
    public async Task TheReasonsOfTheApprovalAreSaved()
    {
        var order = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "A"), PurchaseOrderTestData.LinkedLine(code: "B")]));
        var kept = order.Lines[0];
        var dropped = order.Lines[1];
        var approval = Approval(order, Final(kept, 1m) with { ChangeReason = "Sin existencias" }) with
        {
            RemovedReasons = new Dictionary<Guid, string> { [dropped.Id] = "Descontinuado" },
        };

        await Applier().ApplyApprovedAsync(approval, Later, Ct);

        Assert.Equal(("Sin existencias", "Descontinuado"), (kept.ChangeReason, dropped.ChangeReason));
        Assert.Equal(1, _unitOfWork.Saves);
    }
}
