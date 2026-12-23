using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 611, CA-2, CA-3 y CA-7: el alta del vínculo entre un producto del mayorista y uno propio (existente o por crear). Nada
/// se crea en el catálogo: un producto nuevo queda pendiente hasta que el mayorista confirme.
/// </summary>
public sealed class LinkSupplierProductHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid SupplierId = PurchaseOrderTestData.SupplierId;

    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeWholesaleCatalog _wholesale = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly WholesaleCatalogItem _wholesaleItem;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public LinkSupplierProductHandlerTests()
    {
        _suppliers.Add(SupplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);
        _wholesaleItem = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
    }

    private LinkSupplierProductHandler Handler(Guid? activeTenant = null, params string[] permissions) =>
        new(
            new FakeExecutionContext(
                activeTenant ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions),
            new FakePurchasesClock(PurchaseOrderTestData.Now),
            _suppliers,
            _wholesale,
            _catalog,
            _links,
            _unitOfWork,
            _audit,
            new OwnProductResolver(_catalog),
            new OwnCodeSuggester(_catalog, _links),
            new SupplierProductPreference(_links),
            new LinkSupplierProductValidator());

    private static LinkSupplierProductCommand Command(Guid supplierVariantId, Guid? variantId = null, string? name = null, string? code = null) =>
        new(TenantId, SupplierId, supplierVariantId, variantId, name is null && code is null ? null : new NewSupplierProductRequest(name, code));

    [Fact]
    public async Task LinkingToAnOwnVariantSavesTheLinkAndAudits()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var result = await Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId), Ct);

        var link = Assert.Single(_links.Links);
        Assert.Equal(
            (TenantId, SupplierId, _wholesaleItem.VariantId, "001", own.VariantId),
            (link.TenantId, link.SupplierId, link.SupplierVariantId, link.SupplierCode, link.VariantId));
        Assert.Equal(
            new SupplierProductDto(
                link.Id.Value, SupplierId, _wholesaleItem.VariantId, new OwnProductDto(own.VariantId, "SEG-008", "Guante nitrilo M (par)", false)),
            result);
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((TenantId, PurchasesAuditActions.SupplierProductLinked), (entry.TenantId, entry.Action));
    }

    [Fact]
    public async Task ANewProductIsSavedPendingAndNothingIsCreatedInTheCatalog()
    {
        var result = await Handler().HandleAsync(Command(_wholesaleItem.VariantId, name: " Guante nuevo ", code: " 001-2 "), Ct);

        var link = Assert.Single(_links.Links);
        Assert.True(link.IsPending);
        Assert.Equal(("Guante nuevo", "001-2"), (link.NewProductName, link.NewProductCode));
        Assert.Equal(new OwnProductDto(null, "001-2", "Guante nuevo", true), result.OwnProduct);
        Assert.Empty(_catalog.Variants);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task ALinkedSupplierProductIs409WithItsOwnProduct()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var other = _catalog.Add("SEG-009", "Guante nitrilo L (par)", 19m);
        _links.Seed(SupplierProduct.LinkedTo(TenantId, SupplierId, _wholesaleItem.VariantId, "001", own.VariantId, PurchaseOrderTestData.Now));

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, other.VariantId), Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, error.Code);
        Assert.Equal(new OwnProductDto(own.VariantId, "SEG-008", "Guante nitrilo M (par)", false), error.OwnProduct);
        Assert.Equal(own.VariantId, Assert.Single(_links.Links).VariantId);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    // Un vínculo pendiente tampoco se pisa: ya hay un producto propio por crear.
    [Fact]
    public async Task APendingSupplierProductIs409WithItsOwnProduct()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, SupplierId, _wholesaleItem.VariantId, "001", "Guante nuevo", "001-2", PurchaseOrderTestData.Now));

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId), Ct));

        Assert.Equal(new OwnProductDto(null, "001-2", "Guante nuevo", true), error.OwnProduct);
    }

    // La variante propia ya no existe (la borró un PUT de producto o la sincronización): el vínculo se lee como «sin vincular» y
    // el alta reutiliza la fila en vez de chocar con el índice único.
    [Fact]
    public async Task AnOrphanLinkIsReused()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var orphan = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, SupplierId, _wholesaleItem.VariantId, "001", Guid.CreateVersion7(), PurchaseOrderTestData.Now));

        var result = await Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId), Ct);

        Assert.Same(orphan, Assert.Single(_links.Links));
        Assert.Equal(own.VariantId, orphan.VariantId);
        Assert.Equal(orphan.Id.Value, result.Id);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnOrphanLinkCanBecomeANewProduct()
    {
        var orphan = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, SupplierId, _wholesaleItem.VariantId, "001", Guid.CreateVersion7(), PurchaseOrderTestData.Now));

        await Handler().HandleAsync(Command(_wholesaleItem.VariantId, name: "Guante nuevo", code: "001-2"), Ct);

        Assert.Same(orphan, Assert.Single(_links.Links));
        Assert.True(orphan.IsPending);
        Assert.Equal("001-2", orphan.NewProductCode);
    }

    [Fact]
    public async Task ACodeInUseIs409OnTheCodeField()
    {
        _catalog.Add("001-2", "Interruptor", 19m);
        _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, SupplierId, Guid.CreateVersion7(), "002", "Otro nuevo", "001-3", PurchaseOrderTestData.Now));

        var ownVariant = await Assert.ThrowsAsync<OwnCodeTakenException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, name: "Guante", code: "001-2"), Ct));
        var pending = await Assert.ThrowsAsync<OwnCodeTakenException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, name: "Guante", code: "001-3"), Ct));

        foreach (var error in new[] { ownVariant, pending })
        {
            Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, error.Code);
            Assert.True(error.FieldErrors.ContainsKey("newProduct.code"));
        }

        Assert.Single(_links.Links);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AVariantOfAnotherTenantIsAValidationErrorOnVariantId()
    {
        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, Guid.CreateVersion7()), Ct));

        Assert.Equal(["VariantId"], error.Errors.Select(failure => failure.PropertyName));
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task ExactlyOneTargetIsRequired()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var both = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId, "Guante", "001-2"), Ct));
        var none = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId), Ct));

        Assert.Equal(["VariantId"], both.Errors.Select(failure => failure.PropertyName));
        Assert.Equal(["VariantId"], none.Errors.Select(failure => failure.PropertyName));
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task TheNewProductNeedsANameAndACodeThatFit()
    {
        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(
                Command(_wholesaleItem.VariantId, name: new string('N', SupplierProduct.NewProductNameMaxLength + 1), code: " "), Ct));

        Assert.Equal(
            ["NewProduct.Code", "NewProduct.Name"],
            error.Errors.Select(failure => failure.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ALosingRaceAnswersTheSame409WithTheWinnersOwnProduct()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var winner = _catalog.Add("SEG-009", "Guante nitrilo L (par)", 19m);
        // Otra petición inserta el mismo vínculo justo antes de este guardado y el índice único decide: el guardado perdedor se
        // deshace (sólo queda el ganador).
        _unitOfWork.OnSave = () =>
        {
            _links.Links.Clear();
            _links.Links.Add(
                SupplierProduct.LinkedTo(TenantId, SupplierId, _wholesaleItem.VariantId, "001", winner.VariantId, PurchaseOrderTestData.Now));
        };
        _unitOfWork.SaveFailure = new SupplierProductLinkConflictException(new InvalidOperationException("unique"));

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId), Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, error.Code);
        Assert.Equal(new OwnProductDto(winner.VariantId, "SEG-009", "Guante nitrilo L (par)", false), error.OwnProduct);
    }

    // El ganador confirma entre el candado y la consulta de códigos: el código ya es del propio vínculo ganador, y la perdedora debe
    // responder el 409 del vínculo (con su producto), no el del código.
    [Fact]
    public async Task ALosingRaceOnTheSameNewProductAnswersTheLinkedConflictAndNotTheCodeOne()
    {
        _links.AfterLock = () =>
        {
            _links.AfterLock = null;
            _links.Links.Add(SupplierProduct.ForNewProduct(
                TenantId, SupplierId, _wholesaleItem.VariantId, "001", "Guante nuevo", "001-2", PurchaseOrderTestData.Now));
        };

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, name: "Guante nuevo", code: "001-2"), Ct));

        Assert.Equal(new OwnProductDto(null, "001-2", "Guante nuevo", true), error.OwnProduct);
        Assert.Single(_links.Links);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ItNeedsOrderManageInTheActiveTenant()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var command = Command(_wholesaleItem.VariantId, own.VariantId);

        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(permissions: PurchasesPermissions.OrderRead).HandleAsync(command, Ct));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(activeTenant: Guid.CreateVersion7()).HandleAsync(command, Ct));

        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task ASupplierThatIsNotAWholesalerIs422AndAnUnknownOneIs404()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var external = Guid.CreateVersion7();
        _suppliers.Add(external, "Textiles del Valle");

        var notLinked = await Assert.ThrowsAsync<PurchasesDomainException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId) with { SupplierId = external }, Ct));
        var unknown = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId) with { SupplierId = Guid.CreateVersion7() }, Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierNotLinked, notLinked.Code);
        Assert.Equal("suppliers.supplier.not_found", unknown.Code);
    }

    // Tarjeta 615, CA-2: el primer vínculo de una variante propia es el preferido, y el segundo no lo quita. El candado de la
    // variante se toma antes de contar los demás.
    [Fact]
    public async Task TheFirstLinkIsPreferredAndTheSecondIsNot()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var otherItem = _wholesale.Add("002", 7000m, 15m, 5950m, 19m);

        await Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId), Ct);
        await Handler().HandleAsync(Command(otherItem.VariantId, own.VariantId), Ct);

        Assert.Equal([true, false], _links.Links.Select(link => link.IsPreferred));
        Assert.Equal(2, _unitOfWork.Saves);
    }

    // Un producto nuevo queda pendiente: sin variante no hay a quién preferir.
    [Fact]
    public async Task ANewProductIsNotPreferredWhileItIsPending()
    {
        await Handler().HandleAsync(Command(_wholesaleItem.VariantId, name: "Guante", code: "001-2"), Ct);

        Assert.False(Assert.Single(_links.Links).IsPreferred);
    }

    // Un huérfano preferido que se reutiliza pierde la preferencia de la variante que ya no existe.
    [Fact]
    public async Task ReusingAnOrphanDropsItsOldPreferenceAndTakesTheNewVariantAsFirst()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var orphan = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, SupplierId, _wholesaleItem.VariantId, "001", Guid.CreateVersion7(), PurchaseOrderTestData.Now));
        orphan.SetPreferred(true, PurchaseOrderTestData.Now);

        await Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId), Ct);

        Assert.True(orphan.IsPreferred);
        Assert.Equal(own.VariantId, orphan.VariantId);
    }

    private static LinkSupplierProductCommand ExternalCommand(
        Guid supplierId, Guid? variantId, string? code = "TA-10", decimal? cost = 12500m, string? currency = "COP") =>
        new(TenantId, supplierId, null, variantId, null, code, cost, currency);

    private Guid AddExternalSupplier(string name = "Textiles del Valle")
    {
        var id = Guid.CreateVersion7();
        _suppliers.Add(id, name);
        return id;
    }

    [Fact]
    public async Task AnExternalSupplierIsLinkedWithItsCodeAndCost()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var supplierId = AddExternalSupplier();

        var result = await Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId), Ct);

        var link = Assert.Single(_links.Links);
        Assert.Null(link.SupplierVariantId);
        Assert.Equal(
            (TenantId, supplierId, own.VariantId, "TA-10", 12500m, "COP", true),
            (link.TenantId, link.SupplierId, link.VariantId!.Value, link.SupplierCode, link.Cost?.UnitCost, link.Cost?.Currency, link.IsPreferred));
        Assert.Equal(
            new SupplierProductDto(
                link.Id.Value, supplierId, null, new OwnProductDto(own.VariantId, "SEG-008", "Guante nitrilo M (par)", false)),
            result);
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((TenantId, PurchasesAuditActions.SupplierProductLinked), (entry.TenantId, entry.Action));
    }

    [Fact]
    public async Task AnExternalWithoutACodeKeepsItNullAndASecondOneIsNotPreferred()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var first = AddExternalSupplier("Primero");
        var second = AddExternalSupplier("Segundo");

        await Handler().HandleAsync(ExternalCommand(first, own.VariantId, code: null), Ct);
        await Handler().HandleAsync(ExternalCommand(second, own.VariantId, code: "  "), Ct);

        Assert.Equal([true, false], _links.Links.Select(link => link.IsPreferred));
        Assert.All(_links.Links, link => Assert.Null(link.SupplierCode));
    }

    [Fact]
    public async Task AnExternalWithoutCostOrCurrencyIsAFieldError()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var supplierId = AddExternalSupplier();

        var noCost = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, cost: null), Ct));
        var noCurrency = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, currency: null), Ct));
        var badCurrency = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, currency: "XXX"), Ct));
        var zero = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, cost: 0m), Ct));
        var tooPrecise = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, cost: 1.234m), Ct));
        var longCode = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, code: new string('C', 65)), Ct));
        var noVariant = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, null), Ct));

        Assert.Equal(["UnitCost"], noCost.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["Currency"], noCurrency.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["Currency"], badCurrency.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["UnitCost"], zero.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["UnitCost"], tooPrecise.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["SupplierCode"], longCode.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["VariantId"], noVariant.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Empty(_links.Links);
    }

    // Tarjeta 680, CA-3: «costo y moneda obligatorios» se escribe una vez (AddRequiredTo) y la edición dice lo mismo.
    [Fact]
    public async Task AnExternalWithoutCostAndCurrencySaysBothAreRequired()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var supplierId = AddExternalSupplier();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, cost: null, currency: null), Ct));

        Assert.Equal(
            [("UnitCost", "The unit cost is required."), ("Currency", "The currency is required.")],
            error.Errors.Select(failure => (failure.PropertyName, failure.ErrorMessage)));
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task AnExternalCannotCreateANewProduct()
    {
        var supplierId = AddExternalSupplier();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(
                ExternalCommand(supplierId, Guid.CreateVersion7()) with { NewProduct = new NewSupplierProductRequest("Guante", "G-1") },
                Ct));

        Assert.Contains("NewProduct", error.Errors.Select(failure => failure.PropertyName));
    }

    [Fact]
    public async Task ALinkedSupplierWithoutItsVariantIsAFieldError()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(SupplierId, own.VariantId), Ct));

        Assert.Equal(["SupplierVariantId"], error.Errors.Select(failure => failure.PropertyName));
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task AnExternalWithAVariantOfAnotherTenantIsAFieldErrorAndAnUnknownSupplierIs404()
    {
        var supplierId = AddExternalSupplier();

        var variant = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, Guid.CreateVersion7()), Ct));
        var unknown = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(ExternalCommand(Guid.CreateVersion7(), Guid.CreateVersion7()), Ct));

        Assert.Equal(["VariantId"], variant.Errors.Select(failure => failure.PropertyName));
        Assert.Equal("suppliers.supplier.not_found", unknown.Code);
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task TheSameExternalSupplierAndVariantTwiceIs409WithTheOwnProduct()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var supplierId = AddExternalSupplier();
        await Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId), Ct);

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId, cost: 99m), Ct));

        Assert.Equal(new OwnProductDto(own.VariantId, "SEG-008", "Guante nitrilo M (par)", false), error.OwnProduct);
        Assert.Single(_links.Links);
        Assert.Equal(12500m, _links.Links[0].Cost?.UnitCost);
    }

    [Fact]
    public async Task ALosingExternalRaceAnswersTheSame409WithTheWinnersOwnProduct()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var supplierId = AddExternalSupplier();
        _unitOfWork.OnSave = () => _links.Links.Add(
            SupplierProduct.ForExternal(TenantId, supplierId, own.VariantId, "TA-10", SupplierCost.From(12500m, "COP"), PurchaseOrderTestData.Now));
        _unitOfWork.SaveFailure = new SupplierProductLinkConflictException(new InvalidOperationException("unique"));

        var error = await Assert.ThrowsAsync<SupplierProductAlreadyLinkedException>(() =>
            Handler().HandleAsync(ExternalCommand(supplierId, own.VariantId), Ct));

        Assert.Equal(new OwnProductDto(own.VariantId, "SEG-008", "Guante nitrilo M (par)", false), error.OwnProduct);
    }

    // CA-1 (alta): el costo y el código de un mayorista salen de su catálogo y de su lista.
    [Fact]
    public async Task ACostOnAWholesalerIsRejected()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        foreach (var command in new[]
        {
            Command(_wholesaleItem.VariantId, own.VariantId) with { UnitCost = 11900m },
            Command(_wholesaleItem.VariantId, own.VariantId) with { Currency = "COP" },
            Command(_wholesaleItem.VariantId, own.VariantId) with { UnitCost = 8500m, Currency = "COP" },
        })
        {
            var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => Handler().HandleAsync(command, Ct));
            Assert.Equal(PurchasesErrorCodes.SupplierProductCostFromWholesaler, error.Code);
        }

        Assert.Empty(_links.Links);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Tarjeta 680, CA-2: igual que el PUT, el costo presente de un mayorista es cost_from_wholesaler antes que cualquier error de forma.
    [Fact]
    public async Task ACostOnAWholesalerIsCostFromWholesalerEvenIfTheBodyIsInvalid()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var invalidBodies = new[]
        {
            // Sin destino, con los dos destinos y con código del proveedor: errores de forma que antes ganaban.
            Command(_wholesaleItem.VariantId) with { UnitCost = 11900m },
            Command(_wholesaleItem.VariantId, own.VariantId, name: "Guante", code: "G-1") with { UnitCost = 11900m },
            Command(_wholesaleItem.VariantId, own.VariantId) with { Currency = "COP", SupplierCode = "OTRO" },
            // Un costo que no cabe o una moneda desconocida: ya respondían así.
            Command(_wholesaleItem.VariantId, own.VariantId) with { UnitCost = 0m },
            Command(_wholesaleItem.VariantId, own.VariantId) with { UnitCost = 10.123m },
            Command(_wholesaleItem.VariantId, own.VariantId) with { Currency = "XXX" },
        };

        foreach (var command in invalidBodies)
        {
            var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => Handler().HandleAsync(command, Ct));
            Assert.Equal(PurchasesErrorCodes.SupplierProductCostFromWholesaler, error.Code);
        }

        Assert.Empty(_links.Links);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ACodeOnAWholesalerIsAFieldError()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId) with { SupplierCode = "OTRO" }, Ct));

        Assert.Equal(["SupplierCode"], error.Errors.Select(failure => failure.PropertyName));
        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task AnExternalWriteNeedsOrderManageInTheActiveTenant()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var supplierId = AddExternalSupplier();

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(permissions: PurchasesPermissions.OrderRead).HandleAsync(ExternalCommand(supplierId, own.VariantId), Ct));
        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(activeTenant: Guid.CreateVersion7()).HandleAsync(ExternalCommand(supplierId, own.VariantId), Ct));

        Assert.Empty(_links.Links);
    }

    [Fact]
    public async Task AWholesalerProductThatIsNotVisibleIs422AndAnInactiveRelationshipIs403()
    {
        var own = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var notVisible = await Assert.ThrowsAsync<PurchasesDomainException>(() =>
            Handler().HandleAsync(Command(Guid.CreateVersion7(), own.VariantId), Ct));
        _wholesale.Forbidden = true;
        var inactive = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler().HandleAsync(Command(_wholesaleItem.VariantId, own.VariantId), Ct));

        Assert.Equal(PurchasesErrorCodes.ProductNotVisible, notVisible.Code);
        Assert.Equal(PurchasesErrorCodes.RelationshipInactive, inactive.Code);
        Assert.Empty(_links.Links);
    }
}
