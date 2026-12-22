using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// Las órdenes del módulo. Toda lectura va acotada al tenant; <see cref="Add"/> y <see cref="Remove"/> no lo reciben porque el
/// agregado ya lo lleva.
/// </summary>
public interface IPurchaseOrderRepository
{
    /// <summary>La orden con sus líneas y su historial, o <c>null</c> si no es del tenant.</summary>
    Task<PurchaseOrder?> GetAsync(Guid tenantId, PurchaseOrderId id, CancellationToken cancellationToken);

    void Add(PurchaseOrder order);

    void Remove(PurchaseOrder order);

    /// <summary>
    /// Spec 2026-12-09 §2.5: las órdenes de CUALQUIER tenant cuyo proveedor vinculado es el mayorista
    /// <paramref name="supplierTenantId"/>, con tracking y sin las líneas. Lectura del sistema entre tenants, sólo para la
    /// eliminación del mayorista: ningún handler la expone.
    /// </summary>
    Task<IReadOnlyList<PurchaseOrder>> ListBySupplierTenantAsync(Guid supplierTenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Una página ordenada por <c>created_at DESC, id DESC</c> (D-13), con las líneas cargadas. <paramref name="numberSearch"/>
    /// y <paramref name="supplierIdsMatchingSearch"/> van en OR (D-11).
    /// </summary>
    Task<(IReadOnlyList<PurchaseOrder> Items, int Total)> SearchAsync(
        Guid tenantId,
        PurchaseOrderStatus? status,
        Guid? supplierId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Las órdenes <c>Confirmed</c> del tenant (también las vinculadas al mayorista), la confirmada más reciente primero: ordena por la
    /// fecha de la entrada <c>Confirmed</c> del historial y, a igual fecha, por <c>id DESC</c>. Con las líneas cargadas. Es la lectura
    /// del WMS para recibir (spec T3a §10b.11); sólo lectura. <paramref name="numberSearch"/> y <paramref name="supplierIdsMatchingSearch"/>
    /// van en OR, como en <see cref="SearchAsync"/>.
    /// </summary>
    Task<(IReadOnlyList<PurchaseOrder> Items, int Total)> SearchReceivableAsync(
        Guid tenantId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Cuántas órdenes hay por estado con los mismos filtros de <see cref="SearchAsync"/> salvo el estado, en una sola consulta.
    /// Un estado sin filas no viene: el handler lo completa en 0 (D-18).
    /// </summary>
    Task<IReadOnlyDictionary<PurchaseOrderStatus, int>> CountByStatusAsync(
        Guid tenantId,
        Guid? supplierId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        CancellationToken cancellationToken);

    /// <summary>
    /// Tarjeta 615: lo comprado de cada variante propia a cada proveedor, por <c>(supplierId, variantId)</c>, sin rastreo y sin una
    /// consulta por variante. Sólo entran las variantes pedidas, líneas con cantidad confirmada mayor que 0 (una rechazada no
    /// cuenta) y órdenes <c>Confirmed</c> o <c>Received</c> (una cancelada o en borrador no). Una pareja sin compras no viene.
    /// </summary>
    Task<IReadOnlyList<PurchaseSummary>> SummarizePurchasesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>
    /// Tarjeta 619: los orígenes que llegaron a un producto propio por las líneas de las órdenes vinculadas y que no tienen un vínculo
    /// hacia ese producto: sin vínculo, o con uno hacia <b>otra</b> variante (<see cref="UnlinkedSource.LinkVariantId"/>, que el lector
    /// descarta si esa variante existe). Un vínculo pendiente cuenta como vínculo y no viene. Una sola consulta agrupada por
    /// <c>(variante, proveedor, variante del proveedor)</c>, sin rastreo, con sólo las tablas del módulo; sólo viene un origen con alguna
    /// línea comprada (cantidad confirmada mayor que 0 en una orden <c>Confirmed</c> o <c>Received</c>). Con <paramref name="variantId"/>
    /// sólo los de esa variante.
    /// </summary>
    Task<IReadOnlyList<UnlinkedSource>> ListUnlinkedSourcesAsync(
        Guid tenantId, Guid? variantId, CancellationToken cancellationToken);

    /// <summary>
    /// Tarjeta 619: las órdenes vinculadas <c>Confirmed</c> con una línea de mayorista en esa variante propia, con rastreo, las líneas
    /// cargadas y las filas bloqueadas <c>FOR UPDATE</c> en orden de id. Exige una transacción abierta
    /// (<see cref="IPurchasesUnitOfWork.BeginTransactionAsync"/>). Con la fila bloqueada, quien reciba o edite esa orden a la vez
    /// espera; y si la recepción ganó, la orden ya no es <c>Confirmed</c> y no sale. Las líneas se cargan <b>en otra sentencia</b>,
    /// después del candado: traerlas en la misma leería las de antes de la espera.
    /// </summary>
    Task<IReadOnlyList<PurchaseOrder>> ListConfirmedByVariantForUpdateAsync(
        Guid tenantId, Guid variantId, CancellationToken cancellationToken);

    /// <summary>
    /// Tarjeta 617: el borrador más reciente (<c>created_at</c>, <c>id</c>) que creó <paramref name="memberId"/> para ese proveedor, con esa
    /// moneda y de ese modo (<paramref name="supplierTenantId"/> nulo es externo; uno externo con una línea sin variante propia no
    /// sirve), con rastreo, las líneas cargadas y la fila bloqueada <c>FOR UPDATE</c>; <c>null</c> si no hay ninguno. Nunca el de otra
    /// persona. Exige una transacción abierta (<see cref="IPurchasesUnitOfWork.BeginTransactionAsync"/>): primero toma el candado de
    /// transacción de (tenant, persona, proveedor), porque sin borrador no hay fila que bloquear y dos llamadas a la vez crearían dos.
    /// </summary>
    Task<PurchaseOrder?> FindLatestDraftForUpdateAsync(
        Guid tenantId,
        Guid memberId,
        Guid supplierId,
        Guid? supplierTenantId,
        string currency,
        CancellationToken cancellationToken);
}

/// <summary>
/// Lo comprado de una variante propia a un proveedor (tarjeta 615). <c>ConfirmedReceivedQuantity</c> es la suma de lo confirmado en
/// las órdenes <c>Received</c>; <c>LastPurchasedAt</c> es la fecha de confirmación más reciente de las órdenes <c>Confirmed</c> o
/// <c>Received</c> que traían la variante con cantidad mayor que 0 (no la de recepción).
/// </summary>
public sealed record PurchaseSummary(
    Guid SupplierId, Guid VariantId, decimal ConfirmedReceivedQuantity, DateTimeOffset? LastPurchasedAt);

/// <summary>
/// Un origen sin vínculo (tarjeta 619): el producto de un mayorista que llegó en líneas de órdenes al producto propio
/// <see cref="VariantId"/>. <see cref="LinkVariantId"/> es la variante a la que apunta su vínculo, si lo tiene hacia otra.
/// <see cref="CreatedInCatalog"/> es si alguna línea de ese origen en ese producto, de una orden de cualquier estado, lo creó.
/// <see cref="Code"/>, <see cref="Name"/>, <see cref="Currency"/> y <see cref="UnitCost"/> son los de la línea comprada más reciente
/// (<c>created_at</c>, orden y posición): lo que se usa al crear el producto nuevo.
/// </summary>
public sealed record UnlinkedSource(
    Guid VariantId,
    Guid SupplierId,
    Guid SupplierVariantId,
    Guid? LinkVariantId,
    bool CreatedInCatalog,
    DateTimeOffset FirstOrderedAt,
    string Code,
    string Name,
    string Currency,
    decimal? UnitCost);

/// <summary>
/// El siguiente consecutivo del tenant (<c>OC-0001</c>). Exige una transacción abierta con
/// <see cref="IPurchasesUnitOfWork.BeginTransactionAsync"/>: el candado de la fila serializa dos altas y un alta que falla
/// deshace su número.
/// </summary>
public interface IPurchaseOrderNumberGenerator
{
    Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>Copia de <c>ISupportUnitOfWork</c>: guardar y, para el alta, una transacción explícita con el número.</summary>
public interface IPurchasesUnitOfWork
{
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Abre una transacción sobre la conexión del contexto del módulo. Sin confirmarla, se revierte al liberarla y el
    /// número no se pierde.</summary>
    Task<IPurchasesTransaction> BeginTransactionAsync(CancellationToken cancellationToken);
}

public interface IPurchasesTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Auditoría como puerto propio (mismo contrato que <c>ILoansAuditPublisher</c>): el adaptador acumula la entrada en el contexto
/// del módulo para que se confirme o se revierta con el cambio de negocio (D-16).
/// </summary>
public interface IPurchasesAuditPublisher
{
    void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt);
}

/// <summary>
/// Un proveedor del directorio visto desde Compras. <c>IdentificationType</c> va con el nombre del cable. Mayorista fase 3:
/// <c>LinkedTenantId</c> es el tenant mayorista con que el proveedor está vinculado (null si es externo); una orden lo fija al
/// guardarse (D-10).
/// </summary>
public sealed record PurchasesSupplierRef(
    Guid Id,
    string Name,
    string IdentificationType,
    string IdentificationNumber,
    bool IsActive,
    Guid? LinkedTenantId = null,
    string? Email = null);

/// <summary>El directorio de proveedores; adaptador en Bootstrapper sobre Suppliers. Todo acotado al tenant.</summary>
public interface IPurchasesSupplierLookup
{
    Task<PurchasesSupplierRef?> FindAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken);

    /// <summary>En lote: los ids que no son del tenant no vienen.</summary>
    Task<IReadOnlyDictionary<Guid, PurchasesSupplierRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken);

    /// <summary>Ids de los proveedores cuyo nombre o razón social contiene <paramref name="search"/>, con tope (D-11).</summary>
    Task<IReadOnlyList<Guid>> SearchIdsAsync(Guid tenantId, string search, int take, CancellationToken cancellationToken);
}

/// <summary>
/// Una variante del catálogo con lo que la línea copia: código, nombre visible y tasa de IVA actual (0 sin tasa).
/// <c>TracksInventory</c> es si el producto maneja inventario (tarjeta 611: el stock propio sólo se muestra a quien lo maneja).
/// </summary>
public sealed record PurchasesVariantRef(
    Guid VariantId, string Code, string Name, decimal TaxRatePercent, bool TracksInventory = true, Guid ProductId = default);

/// <summary>
/// Una variante de un producto propio como la lista de proveedores la dibuja (tarjeta 615): <c>OptionsName</c> son los valores de
/// opción unidos con « / » (<c>M / Azul</c>), nulo si el producto no tiene opciones.
/// </summary>
public sealed record PurchasesProductVariant(Guid VariantId, string? OptionsName, bool TracksInventory);

/// <summary>La foto de una línea ya resuelta: la URL pública y la de la miniatura del mismo archivo; <c>null</c> sin foto.</summary>
public sealed record PurchasesLineImage(string? ImageUrl, string? ThumbnailUrl);

/// <summary>El catálogo; adaptador en Bootstrapper sobre Catalog. No filtra por activo (D-6).</summary>
public interface IPurchasesCatalogLookup
{
    Task<IReadOnlyDictionary<Guid, PurchasesVariantRef>> FindVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>
    /// En lote, por id de variante: la foto de la variante o la portada de su producto. Un id que no es del tenant, que no
    /// existe o cuya foto no se resuelve no viene o viene con nulos: nunca falla por una foto.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> FindImagesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>
    /// Cuáles de esos códigos ya los usa una variante propia (de cualquier estado). Igualdad exacta, con mayúsculas: es la del índice
    /// único <c>(tenant_id, code)</c> de Catalog, así que «abc» y «ABC» son dos códigos libres entre sí.
    /// </summary>
    Task<IReadOnlySet<string>> FindExistingCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken);

    /// <summary>La variante propia con ese código exacto, o <c>null</c>.</summary>
    Task<PurchasesVariantRef?> FindVariantByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken);

    /// <summary>
    /// Las variantes del producto, <b>por posición</b>, en una sola lectura (tarjeta 615), o <c>null</c> si el producto no es del
    /// tenant: el handler lo responde 404 <c>catalog.product.not_found</c>.
    /// </summary>
    Task<IReadOnlyList<PurchasesProductVariant>?> FindProductVariantsAsync(
        Guid tenantId, Guid productId, CancellationToken cancellationToken);

    /// <summary>
    /// Hasta <paramref name="take"/> variantes propias en cualquier estado (D-6), por nombre del producto. <paramref name="search"/>
    /// busca en nombre, código y código de barras exacto; sin texto trae las primeras. Es la misma búsqueda del selector de
    /// variantes del WMS (<c>CatalogVariantSearch</c>).
    /// </summary>
    Task<IReadOnlyList<PurchasesVariantRef>> SearchVariantsAsync(
        Guid tenantId, string? search, int take, CancellationToken cancellationToken);
}

/// <summary>
/// El existente propio de cada variante (tarjeta 611): <c>on_hand</c> del dueño propio sumado entre bodegas; adaptador en
/// Bootstrapper sobre el WMS. Devuelve <c>null</c> con el módulo <c>wms</c> apagado (no hay inventario que mostrar). Una variante
/// sin saldo no viene en el diccionario: quien llama decide si es 0 o «sin inventario».
/// </summary>
public interface IPurchasesStockReader
{
    Task<IReadOnlyDictionary<Guid, decimal>?> FindOnHandAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}

/// <summary>
/// Lo que el ledger del WMS dice que entró de cada proveedor (tarjeta 615): la suma de las entradas reales de inventario ligadas a
/// órdenes de compra de ese proveedor, por <c>(supplierId, variantId)</c>. Adaptador en Bootstrapper por SQL por nombre sobre el
/// esquema del WMS: Compras no lo referencia ni el WMS referencia a Compras. Devuelve <c>null</c> con el módulo <c>wms</c> apagado
/// (no hay inventario que leer: quien llama cae a lo confirmado en las órdenes recibidas). Una pareja sin entradas no viene.
/// </summary>
public interface IPurchasesReceiptsReader
{
    Task<IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), decimal>?> SumReceivedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}

/// <summary>
/// Qué órdenes de compra ya empezaron su recepción en el WMS (tarjeta 619, CA-5): tienen un documento de entrada, abierto o cerrado,
/// aunque nadie haya contado, porque ahí quedó copiada la variante de cada línea y el WMS ya no la cambia. Adaptador en Bootstrapper
/// por SQL por nombre sobre <c>wms.inbound_documents</c>: Compras no referencia al WMS.
/// </summary>
public interface IStartedReceptions
{
    /// <summary>
    /// Por cada orden, <b>en orden de id</b>, toma el candado que toma quien abre el documento de entrada del WMS y después lee cuáles
    /// tienen un documento. Sin el candado, el WMS podría copiar la variante vieja mientras Compras la cambia. Exige la transacción de
    /// <see cref="IPurchasesUnitOfWork.BeginTransactionAsync"/> (el candado vive en ella y se suelta al confirmar). Devuelve las que
    /// ya empezaron; con el módulo <c>wms</c> sin documentos, ninguna.
    /// </summary>
    Task<IReadOnlySet<Guid>> LockAndFindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);
}

/// <summary>Nombres visibles de membresías del tenant, en cualquier estado; adaptador en Bootstrapper sobre Tenancy.</summary>
public interface IPurchasesMemberDirectory
{
    Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}

/// <summary>
/// Si el tenant recibe con el WMS (spec T3a §5.6.1): <c>wms.settings.receiving_enabled</c> y el módulo <c>wms</c> encendido. Adaptador
/// en Bootstrapper; sin fila, apagado.
/// </summary>
public interface IReceivingModeReader
{
    Task<bool> IsReceivingEnabledAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// Los productos del proveedor (tarjeta 611, <c>purchases.supplier_products</c>): a qué producto propio corresponde cada producto
/// de un proveedor. Todo acotado al tenant.
/// </summary>
public interface ISupplierProductRepository
{
    /// <summary>Los vínculos del proveedor para esas variantes suyas, sin rastreo.</summary>
    Task<IReadOnlyList<SupplierProduct>> FindManyAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken);

    /// <summary>
    /// Igual, con rastreo y <c>FOR UPDATE</c>, <b>ordenado por id</b> para que dos transacciones tomen los candados en el mismo
    /// orden. Sin fila no hay qué bloquear: el alta concurrente la frena el índice único (<c>PurchasesUnitOfWork</c>). Se llama
    /// <b>después</b> de <see cref="LockVariantsAsync"/> cuando se conoce la variante (tarjeta 690: variante → fila, el orden único de
    /// Compras); la excepción, el aplicador de eventos del mayorista, la documenta en su código.
    /// </summary>
    Task<IReadOnlyList<SupplierProduct>> FindManyForUpdateAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken);

    /// <summary>Los vínculos que apuntan a esas variantes propias (de cualquier proveedor), sin rastreo.</summary>
    Task<IReadOnlyList<SupplierProduct>> ListByVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>Cuáles de esos códigos ya eligió un vínculo pendiente del tenant.</summary>
    Task<IReadOnlySet<string>> FindPendingCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken);

    /// <summary>Tarjeta 615: el vínculo por id (de mayorista, pendiente, huérfano o externo), sin rastreo, o <c>null</c> si no es del tenant.</summary>
    Task<SupplierProduct?> FindAsync(Guid tenantId, SupplierProductId id, CancellationToken cancellationToken);

    /// <summary>Igual, con rastreo y <c>FOR UPDATE</c>: edita o borra con la fila bloqueada, dentro de la transacción del llamador.</summary>
    Task<SupplierProduct?> FindForUpdateAsync(Guid tenantId, SupplierProductId id, CancellationToken cancellationToken);

    /// <summary>
    /// Los vínculos de esa variante propia (de cualquier proveedor), con rastreo y <c>FOR UPDATE</c>, <b>ordenados por id</b>. Se llama
    /// después de <see cref="LockVariantsAsync"/>: el candado de la variante va antes que el de sus filas.
    /// </summary>
    Task<IReadOnlyList<SupplierProduct>> ListByVariantForUpdateAsync(
        Guid tenantId, Guid variantId, CancellationToken cancellationToken);

    /// <summary>
    /// Los vínculos de ese proveedor hacia esas variantes propias, con rastreo y <c>FOR UPDATE</c>, ordenados por id: el costo
    /// confirmado de una orden externa los busca por acá. Sin fila no hay qué bloquear: el candado de la variante y el índice único
    /// frenan al concurrente.
    /// </summary>
    Task<IReadOnlyList<SupplierProduct>> FindBySupplierVariantsForUpdateAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>
    /// Toma el candado de transacción de cada variante propia (<c>pg_advisory_xact_lock</c>, en orden de id). <b>El único camino que
    /// decide quién es el preferido pasa por acá antes de leer o escribir las filas de la variante</b>: sin él, dos primeros
    /// vínculos a la vez se creen los dos el primero. Exige una transacción abierta. <b>Orden único (tarjeta 690):</b> la variante va
    /// antes que las filas de sus vínculos (<see cref="FindManyForUpdateAsync"/>, <see cref="FindForUpdateAsync"/>), y éstas antes que
    /// las órdenes, el WMS y, al guardar, el proveedor. Eliminar un proveedor toma variante, proveedor y filas.
    /// </summary>
    Task LockVariantsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    void Add(SupplierProduct link);

    /// <summary>El borrado de un vínculo no toca stock ni órdenes: las líneas guardan su propia variante (tarjeta 615, CA-5).</summary>
    void Remove(SupplierProduct link);
}

/// <summary>
/// Los ajustes de Compras por tenant (<c>purchases.settings</c>, spec 2026-12-03): una fila por tenant y, sin fila, todo en su
/// valor por defecto. <see cref="FindForUpdateAsync"/> toma la fila con bloqueo dentro de la transacción del llamador.
/// </summary>
public interface IPurchasesSettingsRepository
{
    Task<PurchasesSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<PurchasesSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(PurchasesSettings settings);
}
