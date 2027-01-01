using BuildingBlocks.Domain.Catalog;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Una sola unidad de trabajo por módulo: los repositorios sólo acumulan cambios y el handler guarda una vez, así el
/// cambio, su auditoría y su outbox commitean o se revierten juntos.</summary>
public interface IWmsUnitOfWork
{
    /// <summary>La transacción explícita de los flujos que escriben al ledger: disponerla sin guardar la deshace.</summary>
    Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>Manda los cambios acumulados a la transacción abierta, sin confirmarla: para lo que un SQL posterior necesita ver en la
    /// base. Traduce los errores igual que <see cref="SaveChangesAsync"/>.</summary>
    Task FlushAsync(CancellationToken cancellationToken);

    /// <summary>Sólo para documentos (ajuste, movimiento a reversar, preview): <c>false</c> si otra transacción lo tiene. No espera, y
    /// lo suelta el fin de la transacción. Exige la de <see cref="BeginTransactionAsync"/>.</summary>
    Task<bool> TryLockDocumentAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>El mismo candado de documento que <see cref="TryLockDocumentAsync"/> (misma clave), pero <b>bloqueante</b>: espera a quien lo tenga
    /// en vez de devolver <c>false</c>. Para el camino que no puede responder <c>wms.document.busy</c> (el conteo tardío de un celular sin señal).
    /// Exige la transacción de <see cref="BeginTransactionAsync"/> y lo suelta el fin de ella.</summary>
    Task LockDocumentAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>Lock de transacción <b>bloqueante</b> sobre una clave de negocio (no un documento): quien llega segundo espera a que el
    /// primero confirme en vez de recibir un 409. Exige la de <see cref="BeginTransactionAsync"/> y lo suelta el fin de ella.</summary>
    Task LockAsync(string key, CancellationToken cancellationToken);

    /// <summary><see cref="LockAsync"/> de varias claves en una sentencia y en el orden recibido, que es el de quien llama. Sin claves no
    /// hace nada. Exige la transacción.</summary>
    Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken);

    /// <summary>Como <see cref="LockAllAsync"/> pero compartido: quienes lo toman así no se esperan entre sí, y sí a quien tenga la clave
    /// exclusiva.</summary>
    Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken);

    /// <summary>Guarda. Con una transacción abierta, además la confirma.</summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Suelta lo que el contexto tiene rastreado sin guardar. Para quien comparte el scope con otros (los observadores del hub) y
    /// falló: sin esto, su cambio rastreado lo guardaría el siguiente <see cref="SaveChangesAsync"/> del scope.</summary>
    void DiscardPendingChanges();
}

public enum WmsActorType
{
    Human,
    System,
    ApiKey,
}

/// <summary>
/// Auditoría atómica (RF-102): la entrada se acumula en el <c>WmsDbContext</c> y commitea con el cambio. <c>changedFields</c> viaja
/// como objeto JSON (S23): el recorder de otros módulos guarda <c>[]</c>, pero acá el reporte de auditoría necesita saber qué campo
/// cambió.
/// </summary>
public interface IWmsAuditRecorder
{
    void Record(
        Guid tenantId,
        Guid actorId,
        WmsActorType actorType,
        string action,
        string resourceType,
        string resourceId,
        IReadOnlyDictionary<string, string?> changedFields,
        DateTimeOffset occurredAt);
}

public static class WmsAuditActions
{
    public static class Resources
    {
        public const string Warehouse = "wms.warehouse";
        public const string Location = "wms.location";
        public const string Owner = "wms.owner";
        public const string Profile = "wms.variant_profile";
        public const string Uom = "wms.uom";
        public const string Adjustment = "wms.adjustment";
        public const string Movement = "wms.stock_movement";
        public const string Import = "wms.import";
        public const string Export = "wms.export";
        public const string Task = "wms.task";
        public const string Incident = "wms.incident";
        public const string InboundDocument = "wms.inbound_document";
        public const string Receipt = "wms.receipt";

        /// <summary>T3b §6.1: la placa; el id del recurso es el de la placa.</summary>
        public const string HandlingUnit = "wms.handling_unit";
        public const string InventoryEventStop = "wms.inventory_event_stop";
        public const string Settings = "wms.settings";
        public const string OutboundOrder = "wms.outbound_order";
        public const string OutboundRule = "wms.outbound_rule";
        public const string ShiftSchedule = "wms.shift_schedule";

        /// <summary>El plano de la bodega (spec 2026-12-06); el id del recurso es el de la bodega.</summary>
        public const string WarehouseLayout = "wms.warehouse_layout";

        /// <summary>La productividad de una persona; el id del recurso es su membresía.</summary>
        public const string OperatorProductivity = "wms.operator_productivity";

        /// <summary>Spec 2026-12-07: el catálogo de tipos de equipo del tenant y los equipos de una bodega.</summary>
        public const string EquipmentType = "wms.equipment_type";
        public const string Equipment = "wms.equipment";

        /// <summary>Spec 2026-12-07 (perfil operativo): una versión del perfil; el id del recurso es el de la versión.</summary>
        public const string OperatingProfile = "wms.operating_profile";

        // El id del recurso es la variante destino: una fila cubre todas las etiquetas de una petición.
        public const string RfidTag = "wms.rfid_tag";
    }

    // Etiquetas RFID (967). Una fila por petición con las nuevas y una por cada variante anterior con las reasignadas.
    public const string RfidTagAssigned = "wms.rfid_tag.assigned";
    public const string RfidTagReassigned = "wms.rfid_tag.reassigned";

    // Perfil operativo (spec 2026-12-07 §10). El perfil no va en la auditoría: ya está guardado, inmutable, en la fila de la versión.
    public const string OperatingProfileSaved = "wms.operating_profile.saved";
    public const string OperatingProfileActivated = "wms.operating_profile.activated";

    // Equipos de picking (spec 2026-12-07 §3.2). La siembra de los seis tipos no se audita (S-3): es una escritura del sistema.
    public const string EquipmentTypeCreated = "wms.equipment_type.created";
    public const string EquipmentTypeUpdated = "wms.equipment_type.updated";
    public const string EquipmentTypeDeleted = "wms.equipment_type.deleted";
    public const string EquipmentCreated = "wms.equipment.created";
    public const string EquipmentUpdated = "wms.equipment.updated";
    public const string EquipmentDeleted = "wms.equipment.deleted";

    /// <summary>Spec 2026-12-02 de productividad del supervisor §8.2: quién vio las cifras del equipo (recurso = la bodega) o de una persona.</summary>
    public const string ProductivityViewed = "wms.productivity.viewed";

    /// <summary>Spec 2026-12-01 §7.1: el reemplazo del horario de turnos de una bodega (recurso = la bodega), con lo que cambió.</summary>
    public const string ShiftScheduleUpdated = "wms.shift_schedule.updated";

    /// <summary>Spec 2026-12-06 §2.6: el reemplazo del plano (recurso = la bodega), con <c>building</c> y <c>elements</c> sólo si cambiaron.</summary>
    public const string LayoutUpdated = "wms.layout.updated";

    /// <summary>Spec 2026-12-06 §2.6: una generación de estanterías. Una fila por generación, no una por ubicación (pueden ser 5 000).</summary>
    public const string LayoutRacksGenerated = "wms.layout.racks_generated";

    /// <summary>Spec 2026-12-06 §2.6: el borrado de un elemento del plano con sus ubicaciones.</summary>
    public const string LayoutElementDeleted = "wms.layout.element_deleted";

    // Pedidos de salida (spec T5 §7): liberar, asignar, cancelar y cambiar una regla. Lo automático audita con actor System.
    public const string OutboundReleased = "wms.outbound.released";
    public const string OutboundAllocated = "wms.outbound.allocated";
    public const string OutboundCancelled = "wms.outbound.cancelled";

    // T8 §5.3: el único rastro, en el pedido, de por qué dejó de estar corto sin que nadie pulsara «Asignar».
    public const string OutboundCrossDockPlanned = "wms.outbound.cross_dock_planned";

    // T7 §5.13: el despacho y aceptar el faltante (supervisor), auditados en la misma transacción.
    public const string OutboundDispatched = "wms.outbound.dispatched";
    public const string OutboundShortAccepted = "wms.outbound.short_accepted";
    public const string OutboundRuleUpdated = "wms.outbound_rule.updated";

    /// <summary>Spec WMS 2026-11-28 §4.7: un cambio de los ajustes del tenant; <c>changedFields</c> lleva sólo lo que cambió.</summary>
    public const string SettingsUpdated = "wms.settings.updated";

    public const string WarehouseCreated = "wms.warehouse.created";
    public const string WarehouseUpdated = "wms.warehouse.updated";
    public const string LocationCreated = "wms.location.created";
    public const string LocationUpdated = "wms.location.updated";
    public const string LocationDeleted = "wms.location.deleted";
    public const string OwnerCreated = "wms.owner.created";
    public const string OwnerUpdated = "wms.owner.updated";
    public const string ProfileCreated = "wms.profile.created";
    public const string ProfileUpdated = "wms.profile.updated";
    public const string UomCreated = "wms.uom.created";
    public const string AdjustmentProposed = "wms.adjustment.proposed";
    public const string AdjustmentApproved = "wms.adjustment.approved";
    public const string AdjustmentPosted = "wms.adjustment.posted";
    public const string AdjustmentRejected = "wms.adjustment.rejected";
    public const string StockImported = "wms.stock.imported";
    public const string MovementReversed = "wms.movement.reversed";
    public const string StockExported = "wms.stock.exported";

    // Sólo las acciones del supervisor se auditan (spec 2026-11-26 §6.12): las del operario quedan en la historia de la tarea y en
    // el movimiento del ledger.
    public const string TaskCreated = "wms.task.created";
    public const string TaskPublished = "wms.task.published";
    public const string TaskHeld = "wms.task.held";
    public const string TaskAssigned = "wms.task.assigned";
    public const string TaskUnassigned = "wms.task.unassigned";
    public const string TaskPriorityChanged = "wms.task.priority_changed";
    public const string TaskCancelled = "wms.task.cancelled";
    public const string TaskLineCancelled = "wms.task.line_cancelled";

    // Novedades (spec 2026-11-26 §8.5): sólo las acciones del supervisor se auditan. Lo que declara el operario vive en la historia de
    // la novedad (DA-50).
    public const string IncidentReviewed = "wms.incident.reviewed";
    public const string IncidentResolved = "wms.incident.resolved";
    public const string IncidentRejected = "wms.incident.rejected";

    // Recepción contra la orden de compra (spec T3a §8): abrir, confirmar, descartar y cerrar. Contar no se audita: vive en receipt_counts.
    public const string InboundOpened = "wms.inbound.opened";
    public const string ReceiptConfirmed = "wms.receipt.confirmed";
    public const string ReceiptDiscarded = "wms.receipt.discarded";
    public const string InboundClosed = "wms.inbound.closed";

    /// <summary>T3b §6.1: el operario abrió una caja o un palet en la recepción.</summary>
    public const string HandlingUnitOpened = "wms.handling_unit.opened";
    // Eventos de inventario detenidos (spec 2026-11-28 §3): reintentar y descartar dejan rastro; descartar además dice por qué.
    public const string InventoryEventRetried = "wms.inventory_event.retried";
    public const string InventoryEventDiscarded = "wms.inventory_event.discarded";
}

public interface IWarehouseRepository
{
    void Add(Warehouse warehouse);

    /// <summary>Con sus ubicaciones y rastreada: el agregado necesita el árbol entero para sus reglas.</summary>
    Task<Warehouse?> GetAsync(Guid tenantId, WarehouseId id, CancellationToken ct);

    /// <summary>Si la bodega existe <b>en el tenant</b>, sin cargar el árbol de ubicaciones que <see cref="GetAsync"/> trae: la consulta
    /// liviana del autorizador del hub (spec 2026-11-28 §4.3). Una bodega de otro tenant es lo mismo que una que no existe.</summary>
    Task<bool> ExistsAsync(Guid tenantId, WarehouseId id, CancellationToken ct);

    /// <summary>La bodega principal del tenant (inventario básico §5.3), con sus ubicaciones y rastreada; <c>null</c> si todavía no hay.
    /// Una sola por tenant: lo exige el índice único parcial <c>IX_warehouses_tenant_principal</c>.</summary>
    Task<Warehouse?> FindPrincipalAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Con sus ubicaciones, sin rastreo.</summary>
    Task<IReadOnlyList<Warehouse>> ListAsync(Guid tenantId, bool includeInactive, CancellationToken ct);

    Task<Location?> GetLocationAsync(Guid tenantId, LocationId id, CancellationToken ct);

    /// <summary>El código de cada ubicación pedida del tenant, sin rastreo y sin cargar la bodega: para componer respuestas que corren
    /// con filas bloqueadas. La que no existe en el tenant no viene.</summary>
    Task<IReadOnlyDictionary<LocationId, string>> FindLocationCodesAsync(
        Guid tenantId, IReadOnlyCollection<LocationId> ids, CancellationToken ct);

    Task<Location?> GetVirtualLocationAsync(Guid tenantId, WarehouseId warehouseId, LocationRole role, CancellationToken ct);

    void RemoveLocation(Location location);

    /// <summary>Por código dentro de la bodega (S7: nunca por <c>identifiers</c>). El código se normaliza con
    /// <see cref="LocationCodes.Normalize"/> y se compara ordinal; uno que ni siquiera tiene forma de código no existe, no es un error.
    /// Sin rastreo.</summary>
    Task<Location?> FindLocationByCodeAsync(Guid tenantId, WarehouseId warehouseId, string code, CancellationToken ct);
}

/// <summary>Un tipo de equipo con el dato que la pantalla necesita para ofrecer «Eliminar»: si algún equipo del tenant lo usa.</summary>
public sealed record EquipmentTypeUsage(EquipmentType Type, bool InUse);

public interface IEquipmentTypeRepository
{
    void Add(EquipmentType type);

    void Remove(EquipmentType type);

    /// <summary>Rastreado, para renombrarlo o borrarlo; <c>null</c> si no está en el tenant.</summary>
    Task<EquipmentType?> FindAsync(Guid tenantId, Guid id, CancellationToken ct);

    /// <summary>Sin rastreo y con <c>InUse</c> calculado en la misma consulta; por nombre sin mayúsculas y luego por id.</summary>
    Task<IReadOnlyList<EquipmentTypeUsage>> ListAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Al menos un equipo del tenant, de cualquier bodega y estado, tiene este tipo (lo mismo que frena la FK).</summary>
    Task<bool> IsInUseAsync(Guid tenantId, Guid id, CancellationToken ct);
}

public interface IEquipmentRepository
{
    void Add(Equipment equipment);

    void Remove(Equipment equipment);

    /// <summary>Rastreado; <c>null</c> si no existe en esa bodega del tenant (un equipo de otra bodega tampoco aparece).</summary>
    Task<Equipment?> FindAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken ct);

    /// <summary>Sin rastreo, sólo los de la bodega, por código.</summary>
    Task<IReadOnlyList<Equipment>> ListAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);
}

/// <summary>Las versiones del perfil operativo de una bodega (spec 2026-12-07 §3.4). Todo por tenant y bodega.</summary>
public interface IOperatingProfileRepository
{
    void Add(OperatingProfileVersion version);

    /// <summary>Sin rastreo, de la más nueva a la más vieja.</summary>
    Task<IReadOnlyList<OperatingProfileVersion>> ListAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);

    /// <summary>Rastreada; <c>null</c> si el número no existe en esa bodega (el de otra bodega del tenant tampoco aparece).</summary>
    Task<OperatingProfileVersion?> FindAsync(Guid tenantId, Guid warehouseId, int number, CancellationToken ct);

    /// <summary>Rastreada; <c>null</c> si la bodega no tiene versión activa.</summary>
    Task<OperatingProfileVersion?> FindActiveAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);

    /// <summary>El mayor número de la bodega; 0 sin versiones.</summary>
    Task<int> MaxNumberAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);
}

/// <summary>
/// Lo lee de <c>wms.outbound_orders</c> y <c>wms.tasks</c> (esquema propio, SQL en Infrastructure): el historial de la ventana, sin
/// calcular nada. <c>OperatingProfileFactsCalculator</c> lo convierte en los datos del paso 2.
/// </summary>
public interface IOperatingProfileFactsReader
{
    Task<OperatingProfileFactsSample> ReadAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);
}

/// <summary>
/// Lo que el historial de salidas de una bodega da en una ventana (spec 2026-12-07 §3.4 y §7): pedidos liberados y no cancelados,
/// sus líneas no canceladas y cuántos pedidos tienen un <c>Pick</c> urgente. <c>LinesPerVariant</c> trae una cifra por variante con
/// líneas, en cualquier orden. <c>OperatingProfileFactsCalculator</c> la convierte en los datos del paso 2.
/// </summary>
public sealed record OperatingProfileFactsSample(
    int Orders,
    DateTimeOffset? FirstReleasedAt,
    int Lines,
    decimal Units,
    int UrgentOrders,
    IReadOnlyList<int> LinesPerVariant);

/// <summary>
/// Los seis tipos de equipo de nacimiento (Carro de picking, Estibador manual, Transpaleta eléctrica, Canastilla, Contenedor y
/// Montacargas), una sola vez por tenant: la marca vive en <c>wms.equipment_type_seeds</c>, así que un tipo renombrado o borrado no
/// vuelve (spec 2026-12-07 §4.3). Idempotente y segura ante dos llamadas a la vez; es el segundo caso de P-8 (un GET que escribe).
/// </summary>
public interface IEquipmentTypeSeeds
{
    Task EnsureAsync(Guid tenantId, CancellationToken ct);
}

public interface IOwnerRepository
{
    void Add(Owner owner);

    Task<Owner?> FindAsync(Guid tenantId, OwnerId id, CancellationToken ct);

    /// <summary>Lanza <see cref="InvalidOperationException"/> si falta: sólo <see cref="IWmsProvisioner"/> escribe el Self (S5), así
    /// que quien llama tiene que haber provisionado antes.</summary>
    Task<Owner> GetSelfAsync(Guid tenantId, CancellationToken ct);

    /// <summary>El Self primero, luego por nombre.</summary>
    Task<IReadOnlyList<Owner>> ListAsync(Guid tenantId, CancellationToken ct);
}

public interface IUnitOfMeasureRepository
{
    void Add(UnitOfMeasure uom);

    Task<UnitOfMeasure?> FindAsync(Guid tenantId, UomCode code, CancellationToken ct);

    /// <summary>Las de sistema primero, luego por código.</summary>
    Task<IReadOnlyList<UnitOfMeasure>> ListAsync(Guid tenantId, CancellationToken ct);
}

public interface IVariantProfileRepository
{
    void Add(VariantLogisticsProfile profile);

    Task<VariantLogisticsProfile?> FindAsync(Guid tenantId, Guid variantId, CancellationToken ct);

    Task<IReadOnlyList<VariantLogisticsProfile>> ListAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct);

    /// <summary>P-8: el perfil por defecto nace al primer acceso. Crea con <c>CreateDefault</c> más los identificadores de la variante
    /// y audita <c>ProfileCreated</c> como System; lanza <c>wms.profile.variant_unknown</c> si Catalog no conoce la variante. El
    /// llamador guarda.</summary>
    Task<VariantLogisticsProfile> GetOrCreateDefaultAsync(Guid tenantId, Guid variantId, CancellationToken ct);
}

public interface IIdentifierRepository
{
    void AddRange(IEnumerable<Identifier> identifiers);

    Task<IReadOnlyList<Identifier>> ListByTargetAsync(Guid tenantId, Guid targetId, CancellationToken ct);

    void RemoveRange(IEnumerable<Identifier> identifiers);
}

public interface IRfidTagRepository
{
    void AddRange(IEnumerable<RfidTag> tags);

    /// <summary>Las etiquetas del tenant con esos EPC (ya normalizados), rastreadas. Quien las pide ya tiene <c>RfidTagLock</c>.</summary>
    Task<IReadOnlyList<RfidTag>> ListForUpdateAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct);

    /// <summary>Las mismas, sin rastreo: para consultar.</summary>
    Task<IReadOnlyList<RfidTag>> ListAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct);

    /// <summary>De esas variantes, las que tienen al menos una etiqueta RFID registrada en el tenant, en una sola consulta.</summary>
    Task<IReadOnlySet<Guid>> FindTaggedVariantsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct);
}

/// <summary>
/// El único escritor del Self y de las seis unidades de sistema (S5): <c>INSERT … ON CONFLICT DO NOTHING</c> en una transacción
/// propia. Tenancy no avisa al prender un módulo, así que se provisiona en el primer acceso; los handlers de dueños, unidades y
/// perfiles lo llaman tras autorizar, listados incluidos (P-8: la primera excepción a «un GET no escribe»; la segunda es
/// <see cref="TeamProductivityAudit"/>, que deja quién vio la productividad de quién, y la tercera <see cref="IEquipmentTypeSeeds"/>,
/// que siembra los tipos de equipo con su propia marca).
/// </summary>
public interface IWmsProvisioner
{
    Task EnsureAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>Existencia de la variante en el libro de inventario: saldo físico (no virtual) distinto de cero.</summary>
public interface IVariantStockProbe
{
    Task<bool> HasStockAsync(Guid tenantId, Guid variantId, CancellationToken ct);

    /// <summary>Las variantes de <paramref name="variantIds"/> que tienen existencias, en una sola consulta (listado de perfiles).</summary>
    Task<IReadOnlySet<Guid>> HasStockForManyAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct);
}

public interface ILocationStockProbe
{
    Task<bool> HasStockAsync(Guid tenantId, Guid locationId, CancellationToken ct);
}

public interface IOwnerStockProbe
{
    Task<bool> HasStockAsync(Guid tenantId, Guid ownerId, CancellationToken ct);
}

/// <summary>Lo que Bodegas copia de una variante de Catalog. Ids desconocidos o de otro tenant no aparecen.</summary>
public sealed record WmsVariantSnapshot(
    Guid VariantId,
    Guid ProductId,
    string ProductName,
    string VariantName,
    string Code,
    string? Barcode,
    IReadOnlyList<int> PackagingUnits,
    bool IsActive,
    // Inventario básico (§5.6): el tipo de producto y la unidad de venta que el consumidor necesita para POS y compras, que no los
    // traen en el evento. Al final y con default para no romper a quien ya construye el snapshot.
    ProductKind Kind = ProductKind.Physical,
    SalesUnit SalesUnit = SalesUnit.Unit,
    // Si el producto mueve stock en el inventario básico. Al final y con default, como Kind y SalesUnit.
    bool TracksInventory = true);

/// <summary>Una página de la búsqueda de variantes: los snapshots de la página y cuántas variantes coinciden en total.</summary>
public sealed record WmsVariantPage(IReadOnlyList<WmsVariantSnapshot> Items, int TotalCount);

public interface IWmsCatalogReader
{
    /// <summary>
    /// Una página de variantes del tenant, paginada <b>por variante</b> y ordenada por nombre de producto, posición e id. <paramref name="search"/>
    /// (ya recortado, <c>null</c> es todo) busca por contenido, sin distinguir mayúsculas, en el nombre del producto y en el código de la
    /// variante, y por código de barras <b>exacto</b>. Con <paramref name="activeOnly"/> salen sólo las variantes activas de productos
    /// activos; sin él, todas (G-2 y G-1). Con <paramref name="onlyVariantIds"/> la búsqueda, el total y la página se limitan a esas
    /// variantes (la lista de productos del plano); <c>null</c> no limita y una colección vacía no devuelve ninguna.
    /// </summary>
    Task<WmsVariantPage> SearchVariantsAsync(
        Guid tenantId, string? search, bool activeOnly, IReadOnlyCollection<Guid>? onlyVariantIds, int page, int pageSize,
        CancellationToken ct);

    Task<IReadOnlyList<WmsVariantSnapshot>> GetVariantsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct);

    /// <summary>Todas las variantes cuyo código, sin distinguir mayúsculas, está entre <paramref name="codes"/>. La igualdad exacta de
    /// Catalog no sirve para detectar que <c>abc</c> y <c>ABC</c> son dos variantes distintas con el mismo código escrito.</summary>
    Task<IReadOnlyList<WmsVariantSnapshot>> FindVariantsByCodesAsync(Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken ct);
}

/// <summary>La ciudad de una bodega con su departamento: el formulario necesita los dos para preseleccionar el selector de municipio.</summary>
public sealed record WmsCityRef(Guid CityId, string Name, Guid DepartmentId, string DepartmentName);

/// <summary>Una región de Geography (provincia) para una bodega fuera de Colombia: el país al que pertenece y su nombre.</summary>
public sealed record WmsRegionRef(Guid Id, string CountryCode, string Name);

public interface IWmsGeographyReader
{
    Task<IReadOnlyDictionary<Guid, WmsCityRef>> FindCitiesAsync(IReadOnlyCollection<Guid> cityIds, CancellationToken ct);

    /// <summary>Regiones por id, en lote y con una consulta. Los ids que no existen no salen. Sin ids no consulta.</summary>
    Task<IReadOnlyDictionary<Guid, WmsRegionRef>> FindRegionsAsync(IReadOnlyCollection<Guid> regionIds, CancellationToken ct);
}

/// <summary>Lo que una etiqueta imprime de una ubicación: el código que se codifica en Code 128, la ruta legible y la bodega que
/// da el nombre del archivo.</summary>
public sealed record LocationLabel(string Code, string Path, string WarehouseCode);

/// <summary>RF-004: las etiquetas de ubicación en un solo PDF. Application no sabe cómo se arma; Infrastructure lo hace con una
/// plantilla Typst.</summary>
public interface IWmsLabelRenderer
{
    Task<byte[]> RenderLocationLabelsAsync(IReadOnlyList<LocationLabel> labels, CancellationToken ct);
}

/// <summary>La salida hacia <c>qcode-pdf</c>. Vive aparte del renderer porque la URL y la clave son de <c>Quotations:Pdf</c> y el
/// módulo no puede ver Quotations (WmsLayerTests): el adaptador está en Bootstrapper. Un fallo es una
/// <c>UpstreamServiceException</c> con el código <c>wms.label.render_failed</c> (502), no una excepción de dominio.</summary>
public interface IWmsPdfGateway
{
    Task<byte[]> RenderAsync(string source, object data, string fileName, CancellationToken ct);
}
