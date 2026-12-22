using BuildingBlocks.Application;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 615, CA-2 y CA-7: cambiar el proveedor preferido de una variante. Toma el candado de la variante antes de leer sus
/// vínculos, desmarca el anterior y guarda, marca el nuevo y guarda (dos guardados en una sola transacción: el índice único parcial
/// se comprueba fila a fila), y devuelve toda la lista del producto. Orden de las guardas: 403, 404, 412.
/// </summary>
public sealed class SetPreferredSupplierProductHandlerTests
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

    public SetPreferredSupplierProductHandlerTests() => _variant = _catalog.AddToProduct(_productId, "SEG-008");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SetPreferredSupplierProductHandler Handler(Guid? activeTenant = null, params string[] permissions) => new(
        new FakeExecutionContext(activeTenant ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions),
        new FakePurchasesClock(Later),
        _links,
        _catalog,
        _unitOfWork,
        _audit,
        new ProductSuppliersReader(_catalog, _links, _suppliers, _wholesale, _orders, _receipts));

    private SupplierProduct Seed(string name, bool preferred = false, Guid? variant = null)
    {
        var supplierId = Guid.CreateVersion7();
        _suppliers.Add(supplierId, name);
        var link = _links.Seed(SupplierProduct.ForExternal(TenantId, supplierId, variant ?? _variant.VariantId, "C", 100m, "COP", Now));
        if (preferred)
        {
            link.SetPreferred(true, Now);
        }

        return link;
    }

    private static SetPreferredSupplierProductCommand Command(SupplierProduct link, long? version = null) =>
        new(TenantId, link.Id.Value, version ?? link.Version);

    [Fact]
    public async Task ChangingThePreferredUnmarksThePreviousInTheSameSaveSequence()
    {
        var previous = Seed("Anterior", preferred: true);
        var chosen = Seed("Elegido");
        var versions = (previous.Version, chosen.Version);

        var result = await Handler().HandleAsync(Command(chosen), Ct);

        Assert.Equal((false, true), (previous.IsPreferred, chosen.IsPreferred));
        // Las dos versiones suben: por eso la respuesta es toda la lista.
        Assert.Equal((versions.Item1 + 1, versions.Item2 + 1), (previous.Version, chosen.Version));
        // Dos guardados (el índice único parcial se comprueba fila a fila), el primero desmarca y el segundo marca.
        Assert.Equal(2, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Transactions);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((PurchasesAuditActions.SupplierProductPreferredChanged, TenantId), (entry.Action, entry.TenantId));
        Assert.Equal(["isPreferred"], entry.ChangedFields);
        // Toda la lista del producto, con el preferido primero y las versiones nuevas.
        Assert.Equal([chosen.Id.Value, previous.Id.Value], result.Items.Select(row => row.Id));
        Assert.Equal([true, false], result.Items.Select(row => row.IsPreferred));
        Assert.Equal(
            [chosen.Version, previous.Version],
            result.Items.Select(row => row.Version));
    }

    // El candado de la variante va antes que las filas de la variante.
    [Fact]
    public async Task TheVariantIsLockedBeforeItsRowsAreRead()
    {
        var chosen = Seed("Elegido");

        await Handler().HandleAsync(Command(chosen), Ct);

        Assert.Equal([_variant.VariantId], _links.LockedVariants);
        Assert.Equal(["lock", "variant"], _links.Reads);
    }

    [Fact]
    public async Task MarkingWhenNoneWasPreferredJustMarksIt()
    {
        var chosen = Seed("Elegido");
        Seed("Otro");

        await Handler().HandleAsync(Command(chosen), Ct);

        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal([true, false], _links.Links.Select(link => link.IsPreferred));
    }

    [Fact]
    public async Task MarkingTheOneThatIsAlreadyPreferredIs200WithoutChangesOrAudit()
    {
        var chosen = Seed("Elegido", preferred: true);
        var version = chosen.Version;

        var result = await Handler().HandleAsync(Command(chosen), Ct);

        Assert.Equal(version, chosen.Version);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
        Assert.Single(result.Items);
    }

    [Fact]
    public async Task TheGuardsComeInOrderForbiddenNotFoundStale()
    {
        var link = Seed("Elegido");

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(activeTenant: Guid.CreateVersion7()).HandleAsync(Command(link), Ct));
        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(permissions: PurchasesPermissions.OrderRead).HandleAsync(Command(link), Ct));
        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new SetPreferredSupplierProductCommand(TenantId, Guid.CreateVersion7(), 99), Ct));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(Command(link, version: 99), Ct));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, notFound.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.False(link.IsPreferred);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // La versión del anterior también cuenta: si otra persona cambió el preferido, quien llega con la lista vieja recibe 412 y
    // no pisa lo que se hizo.
    [Fact]
    public async Task AStaleVersionOfTheChosenOneLeavesThePreferredAlone()
    {
        var previous = Seed("Anterior", preferred: true);
        var chosen = Seed("Elegido");
        chosen.Edit("C", 200m, "COP", Now.AddHours(1));

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => Handler().HandleAsync(Command(chosen, version: 1), Ct));

        Assert.True(previous.IsPreferred);
        Assert.False(chosen.IsPreferred);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task APendingOrOrphanLinkIs404()
    {
        var pending = _links.Seed(SupplierProduct.ForNewProduct(TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), "001", "Guante", "G-1", Now));
        var orphan = _links.Seed(SupplierProduct.LinkedTo(TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), "002", Guid.CreateVersion7(), Now));

        foreach (var link in new[] { pending, orphan })
        {
            var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Handler().HandleAsync(Command(link), Ct));
            Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, error.Code);
        }

        Assert.Empty(_links.LockedVariants);
    }
}
