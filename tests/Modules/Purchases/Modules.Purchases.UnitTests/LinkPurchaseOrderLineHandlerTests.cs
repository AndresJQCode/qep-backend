using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 613, CA-4: vincular una línea de una orden confirmada por el mayorista con un producto propio (existente o nuevo, que se
/// crea en el momento). Guarda el vínculo para las próximas compras y resuelve las demás líneas con el mismo producto del proveedor.
/// </summary>
public sealed class LinkPurchaseOrderLineHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Later = PurchaseOrderTestData.Now.AddHours(2);

    private readonly FakeExecutionContext _context = new(TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakePurchasesCatalogWriter _writer = new();
    private readonly FakePurchasesProductImages _images = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeWholesaleCatalog _wholesale = new();

    public LinkPurchaseOrderLineHandlerTests()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LinkPurchaseOrderLineHandler Handler(IExecutionContext? context = null) => new(
        context ?? _context,
        new FakePurchasesClock(Later),
        _orders,
        _links,
        _catalog,
        _writer,
        _unitOfWork,
        _audit,
        new OwnProductResolver(_catalog),
        new SupplierProductPreference(_links),
        new OwnCodeSuggester(_catalog, _links),
        new CreatedProductImageCopier(_images, _wholesale, NullLogger<CreatedProductImageCopier>.Instance),
        new PurchaseOrderComposer(_context, _suppliers, new FakeMemberDirectory(), new FakeReceivingModeReader(), _catalog, _wholesale),
        new LinkPurchaseOrderLineValidator());

    /// <summary>
    /// Una orden confirmada con tres líneas: <c>First</c> y <c>Sibling</c> (que agregó el mayorista) del mismo producto del proveedor
    /// y <c>Other</c> de otro. Ninguna tiene producto propio.
    /// </summary>
    private (PurchaseOrder Order, PurchaseOrderLine First, PurchaseOrderLine Sibling, PurchaseOrderLine Other) SeedOrder()
    {
        var order = PurchaseOrderTestData.SentLinkedOrder([
            PurchaseOrderTestData.LinkedLine(code: "SKU-1"),
            PurchaseOrderTestData.LinkedLine(code: "SKU-2"),
        ]);
        var (first, other) = (order.Lines[0], order.Lines[1]);
        var sibling = new WholesalerFinalLine(null, first.SupplierVariantId!.Value, "SKU-1", "Otra línea de SKU-1", 3m, 10000m, 19m);
        order.ApplyWholesalerApproval(
            [PurchaseOrderTestData.FinalOf(first), PurchaseOrderTestData.FinalOf(other), sibling], PurchaseOrderTestData.Now);
        _orders.Seed(order);
        return (order, first, order.Lines[2], other);
    }

    private static LinkPurchaseOrderLineCommand Command(
        PurchaseOrder order, PurchaseOrderLine line, Guid? variantId = null, string? name = null, string? code = null, long? version = null) =>
        new(
            TenantId,
            order.Id.Value,
            line.Id,
            version ?? order.Version,
            variantId,
            name is null && code is null ? null : new NewSupplierProductRequest(name, code));

    [Fact]
    public async Task LinkingToAnOwnProductSavesTheLinkResolvesTheSiblingsAndAudits()
    {
        var (order, first, sibling, other) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var version = order.Version;

        var detail = await Handler().HandleAsync(Command(order, first, own.VariantId), Ct);

        var link = Assert.Single(_links.Links);
        Assert.Equal(
            (TenantId, order.SupplierId, first.SupplierVariantId, "SKU-1", own.VariantId),
            (link.TenantId, link.SupplierId, (Guid?)link.SupplierVariantId, link.SupplierCode, link.VariantId));
        Assert.Equal(((Guid?)own.VariantId, (Guid?)own.VariantId, (Guid?)null), (first.VariantId, sibling.VariantId, other.VariantId));
        Assert.False(first.CreatedInCatalog);
        Assert.Equal(version + 1, order.Version);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(
            [PurchasesAuditActions.SupplierProductLinked, PurchasesAuditActions.OrderLineLinked],
            _audit.Entries.Select(entry => entry.Action));
        Assert.Equal((order.Version, 1), (detail.Version, detail.UnlinkedLineCount));
    }

    // Tarjeta 615, CA-2: el primer vínculo de una variante propia es el preferido; el segundo, hacia la misma variante, no.
    [Fact]
    public async Task LinkingALineMakesTheFirstLinkPreferred()
    {
        var (order, first, _, other) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        await Handler().HandleAsync(Command(order, first, own.VariantId), Ct);
        await Handler().HandleAsync(Command(order, other, own.VariantId, version: order.Version), Ct);

        Assert.Equal([true, false], _links.Links.Select(link => link.IsPreferred));
        Assert.Equal([own.VariantId, own.VariantId], _links.LockedVariants);
    }

    [Fact]
    public async Task ANewProductIsCreatedNowWithTheConfirmedCostAndItsPhotoIsCopiedAfterTheCommit()
    {
        var (order, first, sibling, _) = SeedOrder();
        _wholesale.ShowPhotoOf(first);
        var copiesWhenSaving = -1;
        _unitOfWork.OnSave = () => copiesWhenSaving = _images.Copies.Count;

        await Handler().HandleAsync(Command(order, first, name: " Guante nuevo ", code: " 001-2 "), Ct);

        Assert.Equal([("001-2", "Guante nuevo", "COP", (decimal?)10000m)], _writer.CreateCalls);
        var created = _writer.Existing["001-2"];
        Assert.Equal(((Guid?)created, true, (Guid?)created, false), (first.VariantId, first.CreatedInCatalog, sibling.VariantId, sibling.CreatedInCatalog));
        var link = Assert.Single(_links.Links);
        Assert.Equal((created, false), (link.VariantId!.Value, link.IsPending));
        // La foto sale del producto del mayorista de esa línea, y sólo después de guardar.
        Assert.Equal(0, copiesWhenSaving);
        var copy = Assert.Single(_images.Copies);
        Assert.Equal(
            (TenantId, PurchaseOrderTestData.SupplierTenantId, first.SupplierVariantId!.Value, created),
            (copy.BuyerTenantId, copy.SupplierTenantId, copy.SupplierVariantId, copy.ProductId));
    }

    // La foto sólo se copia si el comprador la puede ver: el vínculo se guarda igual. Con la relación bloqueada la foto existe y el
    // bloqueo la oculta; sin bloqueo, la lista del mayorista ya no trae la variante.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APhotoTheBuyerCanNoLongerSeeIsNotCopiedAndTheLinkIsSaved(bool relationshipBlocked)
    {
        var (order, first, _, _) = SeedOrder();
        if (relationshipBlocked)
        {
            _wholesale.ShowPhotoOf(first);
            _wholesale.Forbidden = true;
        }

        await Handler().HandleAsync(Command(order, first, name: "Guante nuevo", code: "001-2"), Ct);

        Assert.Empty(_images.Copies);
        Assert.Equal(1, _unitOfWork.Saves);
        var link = Assert.Single(_links.Links);
        Assert.Equal(_writer.Existing["001-2"], link.VariantId);
        Assert.Equal(_writer.Existing["001-2"], first.VariantId);
    }

    [Fact]
    public async Task AFailedPhotoDoesNotFailTheLink()
    {
        var (order, first, _, _) = SeedOrder();
        _wholesale.ShowPhotoOf(first);
        _images.Fails = true;

        await Handler().HandleAsync(Command(order, first, name: "Guante nuevo", code: "001-2"), Ct);

        Assert.NotNull(first.VariantId);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Single(_images.Copies);
    }

    // Un timeout de R2 llega como TaskCanceledException (es OperationCanceledException) con el token de la petición sin cancelar:
    // el vínculo ya está confirmado y no puede terminar en 500.
    [Fact]
    public async Task AStorageTimeoutAfterTheCommitDoesNotFailTheLink()
    {
        var (order, first, _, _) = SeedOrder();
        _wholesale.ShowPhotoOf(first);
        _images.TimesOut = true;

        var detail = await Handler().HandleAsync(Command(order, first, name: "Guante nuevo", code: "001-2"), Ct);

        Assert.NotNull(first.VariantId);
        Assert.NotNull(detail);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Single(_images.Copies);
    }

    // El 409 va antes que el 412: la mesa «ya vinculado» es justo «otra persona la vinculó hace un momento», y esa persona subió la
    // versión; con el 412 primero nunca se vería el producto ya vinculado.
    [Fact]
    public async Task ALinkedSupplierProductIs409WithItsProductEvenWithAnOldVersion()
    {
        var (order, first, _, _) = SeedOrder();
        var linkedTo = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var other = _catalog.Add("SEG-009", "Guante nitrilo L (par)", 19m);
        _links.Seed(SupplierProduct.LinkedTo(
            TenantId, order.SupplierId, first.SupplierVariantId!.Value, "SKU-1", linkedTo.VariantId, PurchaseOrderTestData.Now));

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(Command(order, first, other.VariantId, version: order.Version - 1), Ct));

        Assert.Equal(new OwnProductDto(linkedTo.VariantId, "SEG-008", "Guante nitrilo M (par)", false), error.OwnProduct);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
        Assert.Null(first.VariantId);
    }

    [Fact]
    public async Task RepeatingWithTheLinkedProductAppliesItToTheLine()
    {
        var (order, first, sibling, _) = SeedOrder();
        var linkedTo = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var link = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, order.SupplierId, first.SupplierVariantId!.Value, "SKU-1", linkedTo.VariantId, PurchaseOrderTestData.Now));
        var updatedAt = link.UpdatedAt;

        await Handler().HandleAsync(Command(order, first, linkedTo.VariantId), Ct);

        Assert.Equal(((Guid?)linkedTo.VariantId, (Guid?)linkedTo.VariantId), (first.VariantId, sibling.VariantId));
        Assert.Equal((linkedTo.VariantId, updatedAt), (link.VariantId, link.UpdatedAt));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal([PurchasesAuditActions.OrderLineLinked], _audit.Entries.Select(entry => entry.Action));
    }

    [Fact]
    public async Task ALineThatAlreadyHasThatProductChangesNothing()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        order.LinkLineToCatalog(first.Id, own.VariantId, created: false);
        var version = order.Version;

        var detail = await Handler().HandleAsync(Command(order, first, own.VariantId), Ct);

        Assert.Equal((version, 0), (order.Version, _unitOfWork.Saves));
        Assert.Empty(_audit.Entries);
        Assert.Empty(_links.Links);
        Assert.Equal(own.VariantId, detail.Lines.Single(line => line.Id == first.Id).OwnProduct!.VariantId);
    }

    [Fact]
    public async Task ALineWithAnotherProductIs409WithItsProduct()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var other = _catalog.Add("SEG-009", "Guante nitrilo L (par)", 19m);
        order.LinkLineToCatalog(first.Id, own.VariantId, created: false);

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(Command(order, first, other.VariantId), Ct));

        Assert.Equal(new OwnProductDto(own.VariantId, "SEG-008", "Guante nitrilo M (par)", false), error.OwnProduct);
        Assert.Equal((own.VariantId, 0), (first.VariantId!.Value, _unitOfWork.Saves));
    }

    // La línea ya tiene su producto (X) y el vínculo apunta a otro (Y): una versión vieja es un 412 de la propia línea, no una carrera
    // perdida; responder el 409 con Y mostraría un producto que no es el de la línea.
    [Fact]
    public async Task AnOldVersionOnALineWithItsOwnProductIs412EvenIfTheLinkPointsToAnother()
    {
        var (order, first, _, _) = SeedOrder();
        var lineProduct = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var linkedTo = _catalog.Add("SEG-009", "Guante nitrilo L (par)", 19m);
        order.LinkLineToCatalog(first.Id, lineProduct.VariantId, created: false);
        var link = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, order.SupplierId, first.SupplierVariantId!.Value, "SKU-1", linkedTo.VariantId, PurchaseOrderTestData.Now));

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(Command(order, first, lineProduct.VariantId, version: order.Version - 1), Ct));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
        Assert.Equal(((Guid?)lineProduct.VariantId, (Guid?)linkedTo.VariantId), (first.VariantId, link.VariantId));
    }

    [Fact]
    public async Task APendingLinkIsCompletedWithTheChosenProduct()
    {
        var (order, first, sibling, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var pending = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, first.SupplierVariantId!.Value, "SKU-1", "Guante nuevo", "001-2", PurchaseOrderTestData.Now));

        await Handler().HandleAsync(Command(order, first, own.VariantId), Ct);

        Assert.Same(pending, Assert.Single(_links.Links));
        Assert.Equal(((Guid?)own.VariantId, false, (string?)null, (string?)null), (pending.VariantId, pending.IsPending, pending.NewProductName, pending.NewProductCode));
        Assert.Equal(((Guid?)own.VariantId, (Guid?)own.VariantId), (first.VariantId, sibling.VariantId));
        Assert.Empty(_writer.CreateCalls);
    }

    [Fact]
    public async Task APendingLinkCanReuseItsOwnChosenCode()
    {
        var (order, first, _, _) = SeedOrder();
        var pending = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, first.SupplierVariantId!.Value, "SKU-1", "Guante nuevo", "001-2", PurchaseOrderTestData.Now));

        await Handler().HandleAsync(Command(order, first, name: "Guante nuevo", code: "001-2"), Ct);

        Assert.Same(pending, Assert.Single(_links.Links));
        Assert.Equal(_writer.Existing["001-2"], pending.VariantId);
        Assert.Equal(_writer.Existing["001-2"], first.VariantId);
    }

    [Fact]
    public async Task AnOrphanLinkIsReused()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var orphan = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, order.SupplierId, first.SupplierVariantId!.Value, "SKU-1", Guid.CreateVersion7(), PurchaseOrderTestData.Now));

        await Handler().HandleAsync(Command(order, first, own.VariantId), Ct);

        Assert.Same(orphan, Assert.Single(_links.Links));
        Assert.Equal((Guid?)own.VariantId, orphan.VariantId);
        Assert.Equal((Guid?)own.VariantId, first.VariantId);
    }

    [Fact]
    public async Task ACodeInUseIs409OnTheCodeField()
    {
        var (order, first, _, _) = SeedOrder();
        _catalog.Add("001-2", "Interruptor", 19m);
        _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, order.SupplierId, Guid.CreateVersion7(), "SKU-9", "Otro nuevo", "001-3", PurchaseOrderTestData.Now));

        var ownVariant = await Assert.ThrowsAsync<OwnCodeTakenException>(() =>
            Handler().HandleAsync(Command(order, first, name: "Guante", code: "001-2"), Ct));
        var pending = await Assert.ThrowsAsync<OwnCodeTakenException>(() =>
            Handler().HandleAsync(Command(order, first, name: "Guante", code: "001-3"), Ct));
        // El código que otro producto tomó entre la consulta y el alta: Catalog responde 422 y acá es el mismo 409 del campo.
        _writer.Existing["001-4"] = Guid.CreateVersion7();
        var raced = await Assert.ThrowsAsync<OwnCodeTakenException>(() =>
            Handler().HandleAsync(Command(order, first, name: "Guante", code: "001-4"), Ct));

        foreach (var error in new[] { ownVariant, pending, raced })
        {
            Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, error.Code);
            Assert.True(error.FieldErrors.ContainsKey("newProduct.code"));
        }

        Assert.Single(_links.Links);
        Assert.Null(first.VariantId);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AVariantOfAnotherTenantIsAValidationErrorOnVariantId()
    {
        var (order, first, _, _) = SeedOrder();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(order, first, Guid.CreateVersion7()), Ct));

        Assert.Equal(["VariantId"], error.Errors.Select(failure => failure.PropertyName));
        Assert.Empty(_links.Links);
        Assert.Null(first.VariantId);
    }

    [Fact]
    public async Task ExactlyOneTargetIsRequired()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var both = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(order, first, own.VariantId, "Guante", "001-2"), Ct));
        var none = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(order, first), Ct));
        var longName = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(
                Command(order, first, name: new string('N', SupplierProduct.NewProductNameMaxLength + 1), code: " "), Ct));

        Assert.Equal(["VariantId"], both.Errors.Select(failure => failure.PropertyName));
        Assert.Equal(["VariantId"], none.Errors.Select(failure => failure.PropertyName));
        Assert.Equal(
            ["NewProduct.Code", "NewProduct.Name"],
            longName.Errors.Select(failure => failure.PropertyName).Distinct().Order(StringComparer.Ordinal));
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task AnOldVersionIs412()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(Command(order, first, own.VariantId, version: order.Version - 1), Ct));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_links.Links);
        Assert.Null(first.VariantId);
    }

    [Fact]
    public async Task AnUnknownLineIs404()
    {
        var (order, _, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var stranger = Command(order, order.Lines[0], own.VariantId) with { LineId = Guid.CreateVersion7() };

        var line = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Handler().HandleAsync(stranger, Ct));
        var unknownOrder = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(stranger with { OrderId = Guid.CreateVersion7() }, Ct));

        Assert.Equal(PurchasesErrorCodes.LineNotFound, line.Code);
        Assert.Equal(PurchasesErrorCodes.NotFound, unknownOrder.Code);
    }

    [Fact]
    public async Task AnExternalOrderIs422()
    {
        var external = _orders.Seed(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Confirmed));
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() =>
            Handler().HandleAsync(Command(external, external.Lines[0], own.VariantId), Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierNotLinked, error.Code);
    }

    [Fact]
    public async Task AnOrderThatIsNotConfirmedOrARejectedLineIs409()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var sent = _orders.Seed(PurchaseOrderTestData.SentLinkedOrder());
        var withRejected = PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "SKU-1"), PurchaseOrderTestData.LinkedLine(code: "SKU-2")]);
        withRejected.ApplyWholesalerApproval([PurchaseOrderTestData.FinalOf(withRejected.Lines[0])], PurchaseOrderTestData.Now);
        _orders.Seed(withRejected);

        var notConfirmed = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            Handler().HandleAsync(Command(sent, sent.Lines[0], own.VariantId), Ct));
        var rejected = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            Handler().HandleAsync(Command(withRejected, withRejected.Lines[1], own.VariantId), Ct));

        Assert.Equal(PurchasesErrorCodes.InvalidTransition, notConfirmed.Code);
        Assert.Equal(PurchasesErrorCodes.InvalidTransition, rejected.Code);
        Assert.Empty(_links.Links);
    }

    // La orden ya está confirmada y la línea trae el código y el costo: no hace falta la relación activa, y exigirla dejaría sin poder
    // recibir una orden cuyo distribuidor el mayorista bloqueó.
    [Fact]
    public async Task AnInactiveRelationshipDoesNotPreventLinking()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        _wholesale.Forbidden = true;

        await Handler().HandleAsync(Command(order, first, own.VariantId), Ct);

        Assert.Equal((Guid?)own.VariantId, first.VariantId);
    }

    [Fact]
    public async Task ItNeedsOrderManageInTheActiveTenant()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var command = Command(order, first, own.VariantId);

        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(new FakeExecutionContext(TenantId, PurchasesPermissions.OrderRead)).HandleAsync(command, Ct));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(new FakeExecutionContext(Guid.CreateVersion7(), PurchasesPermissions.OrderManage)).HandleAsync(command, Ct));

        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Null(first.VariantId);
        Assert.Empty(_links.Links);
    }

    // Dos personas a la vez: el índice único decide. La perdedora ve el producto del ganador (409) si pidió otro...
    [Fact]
    public async Task ALosingRaceAnswersTheWinnersProduct()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var winner = _catalog.Add("SEG-009", "Guante nitrilo L (par)", 19m);
        TheOtherPersonLinksFirst(order, first, winner.VariantId);

        var conflict = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(Command(order, first, own.VariantId), Ct));

        Assert.Equal(new OwnProductDto(winner.VariantId, "SEG-009", "Guante nitrilo L (par)", false), conflict.OwnProduct);
    }

    // ...y un 412 si pidió el mismo: ya está vinculado a eso, lo que falló fue la versión de la orden.
    [Fact]
    public async Task ALosingRaceForTheSameProductIs412()
    {
        var (order, first, _, _) = SeedOrder();
        var winner = _catalog.Add("SEG-009", "Guante nitrilo L (par)", 19m);
        TheOtherPersonLinksFirst(order, first, winner.VariantId);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(Command(order, first, winner.VariantId), Ct));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    // Sin un vínculo ganador vigente, la falla es la que era: nadie vinculó, así que no hay un producto que mostrar.
    [Fact]
    public async Task ALostSaveWithoutALinkedWinnerKeepsItsOwnError()
    {
        var (order, first, _, _) = SeedOrder();
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        _unitOfWork.SaveFailure = new RequestConcurrencyException("concurrency.conflict", "The purchase order changed.");

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => Handler().HandleAsync(Command(order, first, own.VariantId), Ct));
    }

    private void TheOtherPersonLinksFirst(PurchaseOrder order, PurchaseOrderLine line, Guid winnerVariantId)
    {
        // El guardado perdedor se deshace: sólo queda el vínculo del ganador.
        _unitOfWork.OnSave = () =>
        {
            _links.Links.Clear();
            _links.Links.Add(
                SupplierProduct.LinkedTo(TenantId, order.SupplierId, line.SupplierVariantId!.Value, "SKU-1", winnerVariantId, Later));
        };
        _unitOfWork.SaveFailure = new SupplierProductLinkConflictException(new InvalidOperationException("unique"));
    }
}
