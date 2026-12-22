using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 615, CA-1, CA-2 y CA-7: editar un vínculo (código, costo y moneda). Orden de las guardas: 403, 404, 412, 422. El costo de
/// un mayorista vinculado sale de su lista y no se escribe; el de un externo (o un mayorista desvinculado) sí.
/// </summary>
public sealed class UpdateSupplierProductHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;
    private static readonly DateTimeOffset Later = Now.AddHours(2);

    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeWholesaleCatalog _wholesale = new() { Currency = "COP" };
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakeReceiptsReader _receipts = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly Guid _productId = Guid.CreateVersion7();
    private readonly PurchasesVariantRef _variant;
    private readonly Guid _externalId = Guid.CreateVersion7();
    private readonly Guid _wholesalerId = Guid.CreateVersion7();

    public UpdateSupplierProductHandlerTests()
    {
        _variant = _catalog.AddToProduct(_productId, "SEG-008");
        _suppliers.Add(_externalId, "Textiles Andinos");
        _suppliers.Add(_wholesalerId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private UpdateSupplierProductHandler Handler(Guid? activeTenant = null, params string[] permissions) => new(
        new FakeExecutionContext(activeTenant ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions),
        new FakePurchasesClock(Later),
        _links,
        _suppliers,
        _catalog,
        _unitOfWork,
        _audit,
        new ProductSuppliersReader(_catalog, _links, _suppliers, new SupplierProductCostReader(_wholesale), new ReceivedQuantityReader(_orders, _receipts)),
        new UpdateSupplierProductValidator());

    private SupplierProduct SeedExternal() =>
        _links.Seed(SupplierProduct.ForExternal(TenantId, _externalId, _variant.VariantId, "TA-10", SupplierCost.From(12500m, "COP"), Now));

    private SupplierProduct SeedWholesaler()
    {
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        return _links.Seed(SupplierProduct.LinkedTo(TenantId, _wholesalerId, item.VariantId, "001", _variant.VariantId, Now));
    }

    private static UpdateSupplierProductCommand Command(
        SupplierProduct link, string? code = "TA-11", decimal? cost = 13000m, string? currency = "COP", long? version = null) =>
        new(TenantId, link.Id.Value, version ?? link.Version, code, cost, currency);

    [Fact]
    public async Task EditingAnExternalSavesTheValuesAuditsAndReturnsTheWholeList()
    {
        var link = SeedExternal();
        var other = _links.Seed(SupplierProduct.ForExternal(TenantId, Guid.CreateVersion7(), _variant.VariantId, "X", SupplierCost.From(100m, "COP"), Now));

        var result = await Handler().HandleAsync(Command(link, "TA-11", 13000.5m, "usd"), Ct);

        Assert.Equal(("TA-11", 13000.5m, "USD", 2L, Later), (link.SupplierCode, link.Cost?.UnitCost, link.Cost?.Currency, link.Version, link.UpdatedAt));
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((TenantId, PurchasesAuditActions.SupplierProductUpdated), (entry.TenantId, entry.Action));
        Assert.Equal(["supplierCode", "unitCost", "currency"], entry.ChangedFields);
        // La respuesta es toda la lista del producto con las versiones nuevas, no sólo la fila.
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2L, result.Items.Single(row => row.Id == link.Id.Value).Version);
        Assert.Equal(other.Version, result.Items.Single(row => row.Id == other.Id.Value).Version);
    }

    [Fact]
    public async Task AnEmptyCodeLeavesItNullAndOnlyTheChangedFieldsAreAudited()
    {
        var link = SeedExternal();

        await Handler().HandleAsync(Command(link, code: "", cost: 12500m, currency: "COP"), Ct);

        Assert.Null(link.SupplierCode);
        Assert.Equal(["supplierCode"], Assert.Single(_audit.Entries).ChangedFields);
    }

    [Fact]
    public async Task WithoutChangesItIs200WithoutAuditingOrRaisingTheVersion()
    {
        var link = SeedExternal();

        var result = await Handler().HandleAsync(Command(link, "TA-10", 12500m, "COP"), Ct);

        Assert.Equal(1L, link.Version);
        Assert.Equal(Now, link.UpdatedAt);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal(1L, Assert.Single(result.Items).Version);
    }

    // CA-1: el costo de un mayorista vinculado sale de su lista; escribirlo es 422 aunque el valor sea igual al de la lista.
    [Fact]
    public async Task ACostOnAWholesalerIs422EvenIfItIsTheSameAsTheList()
    {
        var link = SeedWholesaler();

        foreach (var command in new[]
        {
            Command(link, "001", 11900m, "COP"),
            Command(link, "001", 11900m, null),
            Command(link, "001", null, "COP"),
        })
        {
            var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => Handler().HandleAsync(command, Ct));
            Assert.Equal(PurchasesErrorCodes.SupplierProductCostFromWholesaler, error.Code);
        }

        Assert.Equal((null, null, 1L), (link.Cost?.UnitCost, link.Cost?.Currency, link.Version));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Spec §2.2: con costo presente sobre un mayorista vinculado la respuesta es siempre cost_from_wholesaler, no validation.failed.
    [Fact]
    public async Task ACostOnAWholesalerIsCostFromWholesalerEvenIfItsShapeIsInvalid()
    {
        var link = SeedWholesaler();

        foreach (var command in new[]
        {
            Command(link, "001", 0m, "COP"),
            Command(link, "001", 10.123m, "COP"),
            Command(link, "001", 100m, "XXX"),
        })
        {
            var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => Handler().HandleAsync(command, Ct));
            Assert.Equal(PurchasesErrorCodes.SupplierProductCostFromWholesaler, error.Code);
        }

        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task OnlyTheCodeOfAWholesalerIsEditableAndItsStoredCostStaysNull()
    {
        var link = SeedWholesaler();

        var result = await Handler().HandleAsync(Command(link, "OTRO-1", null, null), Ct);

        Assert.Equal(("OTRO-1", null, null, 2L), (link.SupplierCode, link.Cost?.UnitCost, link.Cost?.Currency, link.Version));
        Assert.Equal(["supplierCode"], Assert.Single(_audit.Entries).ChangedFields);
        // El costo de la respuesta sigue siendo el de su lista, sin IVA.
        Assert.Equal(10000m, Assert.Single(result.Items).UnitCost);
    }

    [Fact]
    public async Task AnUnlinkedWholesalerIsEditedLikeAnExternalWithItsOwnCost()
    {
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var unlinkedId = Guid.CreateVersion7();
        _suppliers.Add(unlinkedId, "Mayorista que se fue");
        var link = _links.Seed(SupplierProduct.LinkedTo(TenantId, unlinkedId, item.VariantId, "001", _variant.VariantId, Now));

        var result = await Handler().HandleAsync(Command(link, "001", 9000m, "COP"), Ct);

        Assert.Equal((9000m, "COP"), (link.Cost?.UnitCost, link.Cost?.Currency));
        Assert.Equal(9000m, Assert.Single(result.Items).UnitCost);
    }

    [Fact]
    public async Task AnExternalNeedsItsCostAndCurrencyAndTheyMustFit()
    {
        var link = SeedExternal();

        var noCost = await Assert.ThrowsAsync<ValidationException>(() => Handler().HandleAsync(Command(link, cost: null), Ct));
        var noCurrency = await Assert.ThrowsAsync<ValidationException>(() => Handler().HandleAsync(Command(link, currency: null), Ct));
        var negative = await Assert.ThrowsAsync<ValidationException>(() => Handler().HandleAsync(Command(link, cost: -1m), Ct));
        var tooPrecise = await Assert.ThrowsAsync<ValidationException>(() => Handler().HandleAsync(Command(link, cost: 1.005m), Ct));
        var badCurrency = await Assert.ThrowsAsync<ValidationException>(() => Handler().HandleAsync(Command(link, currency: "XXX"), Ct));
        var longCode = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(link, code: new string('C', 65)), Ct));

        Assert.Equal(["UnitCost"], noCost.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["Currency"], noCurrency.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["UnitCost"], negative.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["UnitCost"], tooPrecise.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["Currency"], badCurrency.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal(["SupplierCode"], longCode.Errors.Select(failure => failure.PropertyName).Distinct());
        Assert.Equal((12500m, 1L), (link.Cost?.UnitCost, link.Version));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Tarjeta 680, CA-3: la red de la regla compartida de «costo y moneda obligatorios»; nace en verde porque el texto ya era éste.
    [Fact]
    public async Task AnExternalEditWithoutCostAndCurrencySaysBothAreRequired()
    {
        var link = SeedExternal();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(link, cost: null, currency: null), Ct));

        Assert.Equal(
            [("UnitCost", "The unit cost is required."), ("Currency", "The currency is required.")],
            error.Errors.Select(failure => (failure.PropertyName, failure.ErrorMessage)));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Orden de las guardas: 403, 404, 412, 422.
    [Fact]
    public async Task TheGuardsComeInOrderForbiddenNotFoundStaleInvalid()
    {
        var link = SeedExternal();

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(activeTenant: Guid.CreateVersion7()).HandleAsync(Command(link), Ct));
        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(permissions: PurchasesPermissions.OrderRead).HandleAsync(Command(link), Ct));
        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new UpdateSupplierProductCommand(TenantId, Guid.CreateVersion7(), 99, "A", null, null), Ct));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(Command(link, cost: -5m, version: 99), Ct));
        var invalid = await Assert.ThrowsAsync<ValidationException>(() => Handler().HandleAsync(Command(link, cost: -5m), Ct));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, notFound.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Single(invalid.Errors);
        Assert.Equal(1L, link.Version);
    }

    [Fact]
    public async Task AVersionAfterTheLoadedOneIsAlsoStale()
    {
        var link = SeedExternal();
        link.SetPreferred(true, Now.AddHours(1));

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => Handler().HandleAsync(Command(link, version: 1), Ct));
    }

    // Un vínculo pendiente (sin variante) o huérfano (su variante ya no existe) no pertenece a ningún producto: 404.
    [Fact]
    public async Task APendingOrOrphanLinkIs404()
    {
        var pending = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, _wholesalerId, Guid.CreateVersion7(), "001", "Guante", "G-1", Now));
        var orphan = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, _wholesalerId, Guid.CreateVersion7(), "002", Guid.CreateVersion7(), Now));

        foreach (var link in new[] { pending, orphan })
        {
            var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
                Handler().HandleAsync(Command(link, "X", null, null), Ct));
            Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, error.Code);
        }
    }

    [Fact]
    public async Task ALinkOfAnotherTenantIs404InsideThisTenantButTheOtherTenantIs403()
    {
        var link = _links.Seed(SupplierProduct.ForExternal(
            Guid.CreateVersion7(), _externalId, _variant.VariantId, "X", SupplierCost.From(100m, "COP"), Now));

        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new UpdateSupplierProductCommand(TenantId, link.Id.Value, 1, "A", 1m, "COP"), Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, notFound.Code);
    }
}
