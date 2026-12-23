using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Purchases.UnitTests;

internal sealed class FakeExecutionContext(Guid tenantId, params string[] permissions) : IExecutionContext
{
    public Guid SubjectId { get; } = Guid.CreateVersion7();

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => permissions.Contains(permission, StringComparer.Ordinal);
}

internal sealed class FakeSupplierLookup : IPurchasesSupplierLookup
{
    public Dictionary<Guid, PurchasesSupplierRef> Suppliers { get; } = [];

    public int FindManyCalls { get; private set; }

    public PurchasesSupplierRef Add(
        Guid id, string name, bool isActive = true, Guid? linkedTenantId = null, string? email = null)
    {
        var supplier = new PurchasesSupplierRef(id, name, "NIT", "900123456", isActive, linkedTenantId, email);
        Suppliers[id] = supplier;
        return supplier;
    }

    public Task<PurchasesSupplierRef?> FindAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken) =>
        Task.FromResult(Suppliers.GetValueOrDefault(supplierId));

    public Task<IReadOnlyDictionary<Guid, PurchasesSupplierRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken)
    {
        FindManyCalls++;
        IReadOnlyDictionary<Guid, PurchasesSupplierRef> found = supplierIds
            .Where(Suppliers.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => Suppliers[id]);
        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<Guid>> SearchIdsAsync(Guid tenantId, string search, int take, CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> ids = Suppliers.Values
            .Where(supplier => supplier.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(supplier => supplier.Id)
            .Take(take)
            .ToList();
        return Task.FromResult(ids);
    }
}

internal sealed class FakeCatalogLookup : IPurchasesCatalogLookup
{
    public Dictionary<Guid, PurchasesVariantRef> Variants { get; } = [];

    public PurchasesVariantRef Add(string code, string name, decimal taxRatePercent, bool tracksInventory = true, Guid? productId = null)
    {
        var variant = new PurchasesVariantRef(
            Guid.CreateVersion7(), code, name, taxRatePercent, tracksInventory, productId ?? Guid.CreateVersion7());
        Variants[variant.VariantId] = variant;
        return variant;
    }

    /// <summary>Los productos propios con sus variantes por posición (tarjeta 615). Un producto que no está es de otro tenant.</summary>
    public Dictionary<Guid, List<PurchasesProductVariant>> Products { get; } = [];

    /// <summary>Una variante de <paramref name="productId"/>, en la posición siguiente; <paramref name="optionsName"/> nulo = sin opciones.</summary>
    public PurchasesVariantRef AddToProduct(
        Guid productId, string code, string? optionsName = null, bool tracksInventory = true)
    {
        var variant = Add(code, "Producto " + code, 0m, tracksInventory, productId);
        if (!Products.TryGetValue(productId, out var variants))
        {
            Products[productId] = variants = [];
        }

        variants.Add(new PurchasesProductVariant(variant.VariantId, optionsName, tracksInventory));
        return variant;
    }

    public Task<IReadOnlyList<PurchasesProductVariant>?> FindProductVariantsAsync(
        Guid tenantId, Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PurchasesProductVariant>?>(
            Products.TryGetValue(productId, out var variants) ? variants.ToList() : null);

    public Task<IReadOnlyDictionary<Guid, PurchasesVariantRef>> FindVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, PurchasesVariantRef> found = variantIds
            .Where(Variants.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => Variants[id]);
        return Task.FromResult(found);
    }

    /// <summary>Cada consulta de códigos en uso, una entrada por llamada al puerto (tarjeta 619: por lotes, no una por candidato).</summary>
    public List<IReadOnlyCollection<string>> ExistingCodeRequests { get; } = [];

    // Igualdad ordinal, como el índice único de Catalog (tenant_id, code).
    public Task<IReadOnlySet<string>> FindExistingCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        ExistingCodeRequests.Add(codes.ToArray());
        IReadOnlySet<string> found = Variants.Values
            .Select(variant => variant.Code)
            .Where(code => codes.Contains(code))
            .ToHashSet(StringComparer.Ordinal);
        return Task.FromResult(found);
    }

    /// <summary>Cada búsqueda de variantes propias: el texto y el tope que llegaron.</summary>
    public List<(string? Search, int Take)> SearchRequests { get; } = [];

    // Por nombre, como el adaptador; sin texto trae las primeras.
    public Task<IReadOnlyList<PurchasesVariantRef>> SearchVariantsAsync(
        Guid tenantId, string? search, int take, CancellationToken cancellationToken)
    {
        SearchRequests.Add((search, take));
        IReadOnlyList<PurchasesVariantRef> found = Variants.Values
            .Where(variant => search is null
                || variant.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || variant.Code.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(variant => variant.Name, StringComparer.Ordinal)
            .Take(take)
            .ToList();
        return Task.FromResult(found);
    }

    public Task<PurchasesVariantRef?> FindVariantByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken) =>
        Task.FromResult(Variants.Values.FirstOrDefault(variant => string.Equals(variant.Code, code, StringComparison.Ordinal)));

    public Dictionary<Guid, PurchasesLineImage> Images { get; } = [];

    /// <summary>Los ids de cada lectura de fotos, una entrada por llamada al puerto.</summary>
    public List<IReadOnlyCollection<Guid>> ImageRequests { get; } = [];

    public Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> FindImagesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        ImageRequests.Add(variantIds.ToArray());
        IReadOnlyDictionary<Guid, PurchasesLineImage> found = variantIds
            .Where(Images.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => Images[id]);
        return Task.FromResult(found);
    }
}

internal sealed class FakeMemberDirectory : IPurchasesMemberDirectory
{
    public Dictionary<Guid, string> Names { get; } = [];

    public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, string> found = memberIds
            .Where(Names.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => Names[id]);
        return Task.FromResult(found);
    }
}

/// <summary>Switch de recepción del WMS (spec T3a §5.6.1): apagado por defecto, como un tenant sin fila en <c>wms.settings</c>.</summary>
internal sealed class FakeReceivingModeReader(bool enabled = false) : IReceivingModeReader
{
    public bool Enabled { get; set; } = enabled;

    public Task<bool> IsReceivingEnabledAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(Enabled);
}

/// <summary>Los ajustes de Compras en memoria: sin fila, como un tenant que nunca los tocó (confirmar al enviar apagado).</summary>
internal sealed class FakePurchasesSettingsRepository : IPurchasesSettingsRepository
{
    public Dictionary<Guid, PurchasesSettings> Rows { get; } = [];

    public Task<PurchasesSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Rows.GetValueOrDefault(tenantId));

    public Task<PurchasesSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Rows.GetValueOrDefault(tenantId));

    public void Add(PurchasesSettings settings) => Rows[settings.TenantId] = settings;
}

/// <summary>Los productos del proveedor en memoria, acotados al tenant como el repositorio real (tarjeta 611).</summary>
internal sealed class FakeSupplierProductRepository : ISupplierProductRepository
{
    public List<SupplierProduct> Links { get; } = [];

    /// <summary>Corre justo después de tomar el candado, antes de que el llamador siga: otra petición confirma ahí.</summary>
    public Action? AfterLock { get; set; }

    public SupplierProduct Seed(SupplierProduct link)
    {
        Links.Add(link);
        return link;
    }

    public Task<IReadOnlyList<SupplierProduct>> FindManyAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierProduct>>(
            Links
                .Where(link => link.TenantId == tenantId && link.SupplierId == supplierId
                    && link.SupplierVariantId is { } id && supplierVariantIds.Contains(id))
                .ToList());

    public Task<SupplierProduct?> FindAsync(Guid tenantId, SupplierProductId id, CancellationToken cancellationToken) =>
        Task.FromResult(Links.FirstOrDefault(link => link.TenantId == tenantId && link.Id == id));

    public Task<SupplierProduct?> FindForUpdateAsync(Guid tenantId, SupplierProductId id, CancellationToken cancellationToken)
    {
        return FindAsync(tenantId, id, cancellationToken);
    }

    public Task<IReadOnlyList<SupplierProduct>> ListByVariantForUpdateAsync(
        Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<SupplierProduct>>(
            Links.Where(link => link.TenantId == tenantId && link.VariantId == variantId).OrderBy(link => link.Id.Value).ToList());
    }

    public Task<IReadOnlyList<SupplierProduct>> FindBySupplierVariantsForUpdateAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<SupplierProduct>>(
            Links
                .Where(link => link.TenantId == tenantId && link.SupplierId == supplierId
                    && link.VariantId is { } id && variantIds.Contains(id))
                .OrderBy(link => link.Id.Value)
                .ToList());
    }

    /// <summary>
    /// Corre al terminar de esperar el candado de la variante, antes de que el llamador lea las filas: otra petición que tenía el candado
    /// cambia o quita un vínculo durante esa espera.
    /// </summary>
    public Action<IReadOnlyCollection<Guid>>? AfterVariantLock { get; set; }

    public Task LockVariantsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        AfterVariantLock?.Invoke(variantIds);
        return Task.CompletedTask;
    }

    public void Remove(SupplierProduct link) => Links.Remove(link);

    public async Task<IReadOnlyList<SupplierProduct>> FindManyForUpdateAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken)
    {
        var found = await FindManyAsync(tenantId, supplierId, supplierVariantIds, cancellationToken);
        AfterLock?.Invoke();
        return found;
    }

    /// <summary>Cada lectura por variantes propias, con las variantes pedidas: una por llamada, nunca una por variante (tarjeta 617).</summary>
    public List<IReadOnlyCollection<Guid>> ListByVariantsRequests { get; } = [];

    public Task<IReadOnlyList<SupplierProduct>> ListByVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        ListByVariantsRequests.Add(variantIds.ToArray());
        return Task.FromResult<IReadOnlyList<SupplierProduct>>(
            Links.Where(link => link.TenantId == tenantId && link.VariantId is { } id && variantIds.Contains(id)).ToList());
    }

    public Task<IReadOnlySet<string>> FindPendingCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        IReadOnlySet<string> found = Links
            .Where(link => link.TenantId == tenantId && link.NewProductCode is { } code && codes.Contains(code))
            .Select(link => link.NewProductCode!)
            .ToHashSet(StringComparer.Ordinal);
        return Task.FromResult(found);
    }

    public void Add(SupplierProduct link) => Links.Add(link);
}

/// <summary>
/// Lo que el ledger del WMS dice que entró de cada proveedor (tarjeta 615). <see cref="WmsOn"/> apagado es el módulo <c>wms</c>
/// apagado: el puerto devuelve <c>null</c>. Una pareja sin entradas no viene, como la consulta real.
/// </summary>
internal sealed class FakeReceiptsReader : IPurchasesReceiptsReader
{
    public bool WmsOn { get; set; } = true;

    public Dictionary<(Guid SupplierId, Guid VariantId), decimal> Received { get; } = [];

    /// <summary>Cada lectura, con las variantes pedidas: una por llamada, nunca una por variante.</summary>
    public List<IReadOnlyCollection<Guid>> Requests { get; } = [];

    public Task<IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), decimal>?> SumReceivedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        Requests.Add(variantIds.ToArray());
        IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), decimal>? found = WmsOn
            ? Received.Where(pair => variantIds.Contains(pair.Key.VariantId)).ToDictionary(pair => pair.Key, pair => pair.Value)
            : null;
        return Task.FromResult(found);
    }
}

/// <summary>
/// El existente propio por variante (tarjeta 611). <see cref="WmsOn"/> apagado es el módulo <c>wms</c> apagado: el puerto devuelve
/// <c>null</c>. Una variante sin saldo no viene, como la consulta real.
/// </summary>
internal sealed class FakeStockReader : IPurchasesStockReader
{
    public bool WmsOn { get; set; } = true;

    public Dictionary<Guid, decimal> OnHand { get; } = [];

    public Task<IReadOnlyDictionary<Guid, decimal>?> FindOnHandAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, decimal>? found = WmsOn
            ? variantIds.Where(OnHand.ContainsKey).Distinct().ToDictionary(id => id, id => OnHand[id])
            : null;
        return Task.FromResult(found);
    }
}
