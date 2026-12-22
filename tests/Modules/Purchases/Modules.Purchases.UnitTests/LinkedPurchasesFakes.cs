using BuildingBlocks.Application;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.UnitTests;

internal sealed class FakePurchasesClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; } = now;
}

/// <summary>Cualquier sujeto tiene la membresía <see cref="PurchaseOrderTestData.MemberId"/>.</summary>
internal sealed class FakeMembership : IMembershipDirectory
{
    public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<string>?>([]);

    public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(PurchaseOrderTestData.MemberId);

    public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([PurchaseOrderTestData.MemberId]);
}

/// <summary>Las órdenes en memoria, acotadas al tenant como el repositorio real.</summary>
internal sealed class FakePurchaseOrderRepository : IPurchaseOrderRepository
{
    public Task<IReadOnlyList<PurchaseOrder>> ListBySupplierTenantAsync(Guid supplierTenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public List<PurchaseOrder> Orders { get; } = [];

    public PurchaseOrder Seed(PurchaseOrder order)
    {
        Orders.Add(order);
        return order;
    }

    public Task<PurchaseOrder?> GetAsync(Guid tenantId, PurchaseOrderId id, CancellationToken cancellationToken) =>
        Task.FromResult(Orders.FirstOrDefault(order => order.TenantId == tenantId && order.Id == id));

    public void Add(PurchaseOrder order) => Orders.Add(order);

    public void Remove(PurchaseOrder order) => Orders.Remove(order);

    public Task<(IReadOnlyList<PurchaseOrder> Items, int Total)> SearchAsync(
        Guid tenantId,
        PurchaseOrderStatus? status,
        Guid? supplierId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<(IReadOnlyList<PurchaseOrder> Items, int Total)> SearchReceivableAsync(
        Guid tenantId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyDictionary<PurchaseOrderStatus, int>> CountByStatusAsync(
        Guid tenantId,
        Guid? supplierId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>Lo comprado por proveedor y variante que devuelve <see cref="SummarizePurchasesAsync"/> (tarjeta 615).</summary>
    public List<PurchaseSummary> Summaries { get; } = [];

    /// <summary>Cada lectura del resumen, con las variantes pedidas: una por llamada, nunca una por variante.</summary>
    public List<IReadOnlyCollection<Guid>> SummaryRequests { get; } = [];

    public Task<IReadOnlyList<PurchaseSummary>> SummarizePurchasesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        SummaryRequests.Add(variantIds.ToArray());
        return Task.FromResult<IReadOnlyList<PurchaseSummary>>(
            Summaries.Where(summary => variantIds.Contains(summary.VariantId)).ToList());
    }

    /// <summary>Los orígenes sin vínculo que devuelve <see cref="ListUnlinkedSourcesAsync"/> (tarjeta 619).</summary>
    public List<UnlinkedSource> UnlinkedSources { get; } = [];

    /// <summary>Cada lectura de orígenes, con la variante pedida: una por llamada.</summary>
    public List<Guid?> UnlinkedSourceRequests { get; } = [];

    public Task<IReadOnlyList<UnlinkedSource>> ListUnlinkedSourcesAsync(
        Guid tenantId, Guid? variantId, CancellationToken cancellationToken)
    {
        UnlinkedSourceRequests.Add(variantId);
        return Task.FromResult<IReadOnlyList<UnlinkedSource>>(
            UnlinkedSources.Where(source => variantId is null || source.VariantId == variantId).ToList());
    }

    /// <summary>Cada bloqueo de órdenes confirmadas por variante (tarjeta 619), con la variante pedida.</summary>
    public List<Guid> ConfirmedByVariantRequests { get; } = [];

    // Las mismas reglas que la consulta real: Confirmed, vinculada y con una línea de mayorista en esa variante, en orden de id.
    public Task<IReadOnlyList<PurchaseOrder>> ListConfirmedByVariantForUpdateAsync(
        Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        ConfirmedByVariantRequests.Add(variantId);
        return Task.FromResult<IReadOnlyList<PurchaseOrder>>(
            Orders
                .Where(order => order.TenantId == tenantId
                    && order.IsLinked
                    && order.Status == PurchaseOrderStatus.Confirmed
                    && order.Lines.Any(line => line.VariantId == variantId && line.SupplierVariantId is not null))
                .OrderBy(order => order.Id.Value)
                .ToList());
    }

    /// <summary>Cada búsqueda del borrador (tarjeta 617): quién, de qué proveedor, de qué modo y en qué moneda.</summary>
    public List<(Guid TenantId, Guid MemberId, Guid SupplierId, Guid? SupplierTenantId, string Currency)> DraftRequests { get; } = [];

    // Las mismas reglas que la consulta real: sólo el borrador de quien llama, de ese proveedor, de esa moneda y de ese modo (una
    // externa con una línea sin variante propia no sirve), el más reciente.
    public Task<PurchaseOrder?> FindLatestDraftForUpdateAsync(
        Guid tenantId,
        Guid memberId,
        Guid supplierId,
        Guid? supplierTenantId,
        string currency,
        CancellationToken cancellationToken)
    {
        DraftRequests.Add((tenantId, memberId, supplierId, supplierTenantId, currency));
        return Task.FromResult(
            Orders
                .Where(order => order.TenantId == tenantId
                    && order.CreatedByMemberId == memberId
                    && order.SupplierId == supplierId
                    && order.Status == PurchaseOrderStatus.Draft
                    && order.Currency == currency
                    && order.SupplierTenantId == supplierTenantId
                    && (order.IsLinked || order.Lines.All(line => line.VariantId is not null)))
                .OrderByDescending(order => order.CreatedAt)
                .ThenByDescending(order => order.Id.Value)
                .FirstOrDefault());
    }
}

internal sealed class FakePurchaseOrderNumbers : IPurchaseOrderNumberGenerator
{
    private long _next;

    public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(++_next);
}

internal sealed class FakePurchasesUnitOfWork : IPurchasesUnitOfWork
{
    public int Saves { get; private set; }

    public int Transactions { get; private set; }

    /// <summary>Cuántas transacciones se confirmaron (tarjeta 619: la foto se copia después de la confirmación).</summary>
    public int Commits { get; private set; }

    /// <summary>Corre antes de guardar: una prueba lo usa para que «otra petición» gane la carrera justo antes del guardado.</summary>
    public Action? OnSave { get; set; }

    /// <summary>Con valor, el guardado lanza esto (el choque de un índice único que traduce el unit of work real).</summary>
    public Exception? SaveFailure { get; set; }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        // Como EF: con el token ya cancelado no guarda nada.
        cancellationToken.ThrowIfCancellationRequested();
        OnSave?.Invoke();
        if (SaveFailure is { } failure)
        {
            throw failure;
        }

        Saves++;
        return Task.CompletedTask;
    }

    public Task<IPurchasesTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        Transactions++;
        return Task.FromResult<IPurchasesTransaction>(new FakeTransaction(this));
    }

    private sealed class FakeTransaction(FakePurchasesUnitOfWork owner) : IPurchasesTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            owner.Commits++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed record PurchasesAuditEntry(Guid TenantId, Guid ActorId, string Action, IReadOnlyCollection<string> ChangedFields);

internal sealed class FakePurchasesAudit : IPurchasesAuditPublisher
{
    public List<PurchasesAuditEntry> Entries { get; } = [];

    public void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt) =>
        Entries.Add(new PurchasesAuditEntry(tenantId, actorId, action, changedFields));
}

/// <summary>
/// El catálogo del mayorista visto por el comprador. Una variante que no está es la que el adaptador real rechaza con
/// <c>wholesale.product.not_visible</c>; con <see cref="Forbidden"/> la relación no está activa (403).
/// </summary>
internal sealed class FakeWholesaleCatalog : IWholesaleCatalog
{
    public string Currency { get; set; } = "USD";

    public Dictionary<Guid, WholesaleCatalogItem> Items { get; } = [];

    public bool Forbidden { get; set; }

    public List<(Guid BuyerTenantId, Guid WholesalerTenantId, string? Search, int Page, int PageSize)> Searches { get; } = [];

    public WholesaleCatalogItem Add(string code, decimal basePrice, decimal discountPercent, decimal listPrice, decimal taxRatePercent)
    {
        var item = new WholesaleCatalogItem(Guid.CreateVersion7(), code, "Producto " + code, basePrice, discountPercent, listPrice, taxRatePercent);
        Items[item.VariantId] = item;
        return item;
    }

    /// <summary>Spec 2026-11-20: el árbol que el mayorista le deja ver al comprador, en el orden que lo da.</summary>
    public List<WholesaleCategory> Categories { get; } = [];

    /// <summary>El <c>categoryId</c> de cada búsqueda, en el mismo orden que <see cref="Searches"/>.</summary>
    public List<Guid?> SearchCategoryIds { get; } = [];

    public Task<IReadOnlyList<WholesaleCategory>> ListCategoriesAsync(
        Guid buyerTenantId, Guid wholesalerTenantId, CancellationToken cancellationToken)
    {
        EnsureAllowed();
        return Task.FromResult<IReadOnlyList<WholesaleCategory>>(Categories.ToList());
    }

    public Task<WholesaleCatalogPage> SearchAsync(
        Guid buyerTenantId,
        Guid wholesalerTenantId,
        string? search,
        Guid? categoryId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        EnsureAllowed();
        Searches.Add((buyerTenantId, wholesalerTenantId, search, page, pageSize));
        SearchCategoryIds.Add(categoryId);
        return Task.FromResult(new WholesaleCatalogPage(Currency, "Distribuidor estándar", 15m, Items.Values.ToList(), Items.Count, ShowPrices));
    }

    public Task<(string Currency, IReadOnlyDictionary<Guid, WholesaleCatalogItem> Items, bool ShowPrices)> PriceAsync(
        Guid buyerTenantId, Guid wholesalerTenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        EnsureAllowed();
        var missing = variantIds.FirstOrDefault(id => !Items.ContainsKey(id));
        if (missing != Guid.Empty)
        {
            throw new PurchasesDomainException(PurchasesErrorCodes.ProductNotVisible, "Not visible.");
        }

        IReadOnlyDictionary<Guid, WholesaleCatalogItem> found = variantIds.Distinct().ToDictionary(id => id, id => Items[id]);
        return Task.FromResult((Currency, found, ShowPrices));
    }

    /// <summary>Spec 2026-11-19: el flag vivo de la lista del mayorista (por defecto se muestran).</summary>
    public bool ShowPrices { get; set; } = true;

    public Dictionary<Guid, PurchasesLineImage> Images { get; } = [];

    /// <summary>La foto del producto del mayorista de esa línea, visible para el comprador (mientras <see cref="Forbidden"/> sea falso).</summary>
    public void ShowPhotoOf(PurchaseOrderLine line) =>
        Images[line.SupplierVariantId!.Value] = new PurchasesLineImage(null, null);

    /// <summary>Cada lectura de fotos, una entrada por llamada al puerto.</summary>
    public List<(Guid BuyerTenantId, Guid WholesalerTenantId, IReadOnlyCollection<Guid> VariantIds)> ImageRequests { get; } = [];

    /// <summary>Con valor, la lectura de fotos visibles lanza esto (una caída de la base o del adaptador).</summary>
    public Exception? ImagesFailure { get; set; }

    // Como el adaptador: sin relación no lanza, no devuelve nada.
    public Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> FindVisibleImagesAsync(
        Guid buyerTenantId, Guid wholesalerTenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        ImageRequests.Add((buyerTenantId, wholesalerTenantId, variantIds.ToArray()));
        if (ImagesFailure is { } failure)
        {
            throw failure;
        }

        IReadOnlyDictionary<Guid, PurchasesLineImage> found = Forbidden
            ? new Dictionary<Guid, PurchasesLineImage>()
            : variantIds.Where(Images.ContainsKey).Distinct().ToDictionary(id => id, id => Images[id]);
        return Task.FromResult(found);
    }

    /// <summary>Tarjeta 615: las variantes que el mayorista no deja ver al distribuidor aunque estén en su catálogo.</summary>
    public HashSet<Guid> HiddenVariants { get; } = [];

    /// <summary>Cada lectura de precios visibles: una por llamada al puerto, con el mayorista y las variantes pedidas.</summary>
    public List<(Guid WholesalerTenantId, IReadOnlyCollection<Guid> VariantIds)> VisiblePriceRequests { get; } = [];

    // Como el adaptador: sin relación, con los precios ocultos o con una variante no visible no lanza, no la devuelve.
    public Task<(string Currency, IReadOnlyDictionary<Guid, WholesaleCatalogItem> Items)> FindVisiblePricesAsync(
        Guid buyerTenantId, Guid wholesalerTenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        VisiblePriceRequests.Add((wholesalerTenantId, variantIds.ToArray()));
        if (Forbidden || !ShowPrices)
        {
            return Task.FromResult<(string, IReadOnlyDictionary<Guid, WholesaleCatalogItem>)>(
                (string.Empty, new Dictionary<Guid, WholesaleCatalogItem>()));
        }

        IReadOnlyDictionary<Guid, WholesaleCatalogItem> found = variantIds
            .Where(id => Items.ContainsKey(id) && !HiddenVariants.Contains(id))
            .Distinct()
            .ToDictionary(id => id, id => Items[id]);
        return Task.FromResult((Currency, found));
    }

    private void EnsureAllowed()
    {
        if (Forbidden)
        {
            throw new RequestForbiddenException(PurchasesErrorCodes.RelationshipInactive, "Inactive.");
        }
    }
}

/// <summary>El pedido del mayorista en memoria: anota cada envío y cada anulación.</summary>
internal sealed class FakeWholesaleOrderIntake : IWholesaleOrderIntake
{
    public List<WholesaleIntakeRequest> Submitted { get; } = [];

    public List<(Guid BuyerTenantId, Guid WholesalerTenantId, Guid PurchaseOrderId, string Number, Guid? OrderId)> Cancelled { get; } = [];

    /// <summary>Con valor, el próximo envío devuelve este resultado (un pedido que ya existía).</summary>
    public WholesaleIntakeResult? Existing { get; set; }

    public Exception? CancelFailure { get; set; }

    /// <summary>Corre justo cuando el mayorista ya cumplió (envió o anuló): una prueba lo usa para cancelar el token del llamador en ese
    /// momento.</summary>
    public Action? OnAnswered { get; set; }

    public Guid OrderId { get; } = Guid.CreateVersion7();

    /// <summary>Spec 2026-11-19: el flag vivo de la lista con que el intake crea el pedido (por defecto se muestran).</summary>
    public bool ShowPrices { get; set; } = true;

    public Task<WholesaleIntakeResult> SubmitAsync(WholesaleIntakeRequest request, CancellationToken cancellationToken)
    {
        Submitted.Add(request);
        OnAnswered?.Invoke();
        if (Existing is { } existing)
        {
            return Task.FromResult(existing);
        }

        // El pedido nuevo conserva los ids de línea de la orden; el costo es el del precio de lista sin IVA (11900 @19 → 10000).
        var lines = request.Lines
            .Select(line => new LinkedLineSnapshot(
                line.PurchaseOrderLineId, line.VariantId, "SKU", "Producto", line.Quantity, 10000m, 19m, 12500m, 4.8m, 11900m))
            .ToList();
        return Task.FromResult(new WholesaleIntakeResult(OrderId, "PED-0042", "USD", lines, AlreadyExisted: false, ShowPrices));
    }

    public Task CancelAsync(
        Guid buyerTenantId,
        Guid wholesalerTenantId,
        Guid purchaseOrderId,
        string purchaseOrderNumber,
        Guid? orderId,
        CancellationToken cancellationToken)
    {
        if (CancelFailure is { } failure)
        {
            throw failure;
        }

        Cancelled.Add((buyerTenantId, wholesalerTenantId, purchaseOrderId, purchaseOrderNumber, orderId));
        OnAnswered?.Invoke();
        return Task.CompletedTask;
    }
}

/// <summary>El catálogo del comprador para el vínculo: sólo crea (nunca reutiliza por código, tarjeta 613).</summary>
internal sealed class FakePurchasesCatalogWriter : IPurchasesCatalogWriter
{
    /// <summary>Los códigos que ya usa un producto propio, con su variante.</summary>
    public Dictionary<string, Guid> Existing { get; } = new(StringComparer.Ordinal);

    /// <summary>Los códigos cuyo alta falla (índice único, nombre largo…).</summary>
    public HashSet<string> Failing { get; } = new(StringComparer.Ordinal);

    /// <summary>Cada alta de un producto de vínculo (nunca reutiliza), en el orden en que llegó.</summary>
    public List<(string Code, string Name, string Currency, decimal? UnitCost)> CreateCalls { get; } = [];

    // Como el real: un código que ya usa un producto es catalog.product.code_taken, nunca una variante reutilizada.
    public Task<PurchasesCatalogEntry> CreateVariantAsync(PurchasesCatalogDraft draft, CancellationToken cancellationToken)
    {
        CreateCalls.Add((draft.Code, draft.Name, draft.Currency, draft.UnitCost));
        if (Failing.Contains(draft.Code))
        {
            throw new InvalidOperationException($"Could not create '{draft.Code}'.");
        }

        if (Existing.ContainsKey(draft.Code))
        {
            throw new FakeCodeTakenException();
        }

        var created = Guid.CreateVersion7();
        Existing[draft.Code] = created;
        return Task.FromResult(new PurchasesCatalogEntry(created, ProductId: created));
    }
}

/// <summary>El 422 <c>catalog.product.code_taken</c> de Catalog, que Compras reconoce por su código y no por su tipo.</summary>
internal sealed class FakeCodeTakenException()
    : BuildingBlocks.Domain.DomainException(PurchasesErrorCodes.OwnCodeTaken, "Another product already uses that code.");

/// <summary>El copiador de imágenes del mayorista: anota lo pedido, o falla si se le indica.</summary>
internal sealed class FakePurchasesProductImages : IPurchasesProductImages
{
    public List<PendingProductImage> Copies { get; } = [];

    public bool Fails { get; set; }

    /// <summary>Un timeout del almacén: llega como <see cref="TaskCanceledException"/> aunque nadie canceló la petición.</summary>
    public bool TimesOut { get; set; }

    public Task CopyAsync(PendingProductImage image, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Copies.Add(image);
        if (TimesOut)
        {
            throw new TaskCanceledException("Storage timed out.");
        }

        return Fails ? throw new InvalidOperationException("Storage is down.") : Task.CompletedTask;
    }
}

/// <summary>La moneda por defecto del tenant (tarjeta 617: contra cuál se llama «otra moneda» en las ofertas).</summary>
internal sealed class FakeTenantDefaultCurrency(string currency = "COP") : ITenantDefaultCurrency
{
    public Task<string> GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(currency);
}

/// <summary>
/// Las órdenes que ya empezaron su recepción en el WMS (tarjeta 619): las que se siembran en <see cref="Started"/>. Anota cada lectura,
/// con las órdenes pedidas, para comprobar que se lee una sola vez y con todas.
/// </summary>
internal sealed class FakeStartedReceptions : IStartedReceptions
{
    public HashSet<Guid> Started { get; } = [];

    public List<IReadOnlyCollection<Guid>> Requests { get; } = [];

    public Task<IReadOnlySet<Guid>> LockAndFindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        Requests.Add(orderIds.ToArray());
        IReadOnlySet<Guid> found = orderIds.Where(Started.Contains).ToHashSet();
        return Task.FromResult(found);
    }
}
