using Modules.Shopify.Domain;

namespace Modules.Shopify.Application;

/// <summary>Las tiendas (§6.1). Todo método recibe <c>tenantId</c>; lo agregado commitea con <see cref="IShopifyUnitOfWork"/>.</summary>
public interface IShopifyStoreRepository
{
    Task<ShopifyStore?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    void Add(ShopifyStore store);

    /// <summary>Al nacer la tienda de una conexión, pasa a <paramref name="connectionId"/> las filas <c>Waiting</c> del espejo del
    /// mismo tenant cuyas tiendas tienen el mismo <paramref name="shopDomain"/> y otra conexión: las que dejó una conexión que se
    /// borró antes de volver a enlazar la tienda (D-S23). Así la conciliación y el reintento, que trabajan con la conexión actual,
    /// las retoman. Las filas terminales no se tocan, ni una cuyo pedido ya tenga fila en la conexión nueva. Escribe en el acto
    /// (no espera al commit) y sube la versión de cada fila; repetirla no cambia nada. Devuelve cuántas filas pasaron.</summary>
    Task<int> AdoptWaitingOrdersAsync(Guid tenantId, Guid connectionId, string shopDomain, CancellationToken cancellationToken);

    /// <summary>§5.5: <c>shop/redact</c> encuentra la tienda por su dominio aunque la conexión y su ruta se hayan borrado.
    /// Sin <c>tenantId</c> a propósito: el webhook no sabe de qué tenant es la tienda. Puede devolver más de una si la
    /// tienda se enlazó a otro tenant después.</summary>
    Task<IReadOnlyList<ShopifyStore>> FindByShopDomainAsync(string shopDomain, CancellationToken cancellationToken);

    /// <summary>§7 <c>GET /stores</c>: las tiendas del tenant, sin tracking.</summary>
    Task<IReadOnlyList<ShopifyStore>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>El espejo de pedidos (§5.4). Todo método recibe <c>tenantId</c>.</summary>
public interface IShopifyOrderMirrorRepository
{
    Task<ShopifyOrderMirror?> FindAsync(Guid tenantId, Guid connectionId, long shopifyOrderId, CancellationToken cancellationToken);

    void Add(ShopifyOrderMirror row);

    /// <summary>§6.2.1 paso 2: el <c>qep_customer_id</c> que el espejo de esta tienda ya anotó para ese comprador de Shopify, del
    /// pedido más reciente que lo tenga; <c>null</c> si nunca se anotó. Consulta propia del módulo (usa
    /// <c>IX_shopify_orders_connection_customer</c>).</summary>
    Task<Guid?> FindSeenCustomerIdAsync(Guid tenantId, Guid connectionId, long shopifyCustomerId, CancellationToken cancellationToken);

    /// <summary>§5.5 <c>shop/redact</c>: borra en el acto (no espera al commit) las filas de la tienda.</summary>
    Task<int> DeleteByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>§5.3 y §6.4: las filas <c>Waiting</c> de la tienda, los pedidos más viejos primero (<c>shopify_created_at</c>, luego
    /// el id), hasta <paramref name="limit"/>. Sin tracking: la conciliación las vuelve a pasar por la ingesta, que las relee.</summary>
    Task<IReadOnlyList<ShopifyWaitingOrder>> ListWaitingAsync(Guid tenantId, Guid connectionId, int limit, CancellationToken cancellationToken);

    /// <summary>§7: una fila por su id, con tracking (el reintento y «Marcar como revisado» la escriben).</summary>
    Task<ShopifyOrderMirror?> FindByIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>§7 <c>GET /orders</c>: la página del espejo, los pedidos más recientes primero (<c>shopify_created_at</c> y luego
    /// el id, descendentes), sin tracking, y el total del filtro.</summary>
    Task<(IReadOnlyList<ShopifyOrderMirror> Items, int Total)> SearchAsync(
        Guid tenantId, ShopifyOrderFilter filter, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>§7 <c>GET /orders/summary</c>: los cuatro contadores en una consulta. <paramref name="importedSince"/> es el
    /// comienzo del día de hoy en el huso del tenant.</summary>
    Task<ShopifyOrderCounts> CountAsync(Guid tenantId, DateTimeOffset importedSince, CancellationToken cancellationToken);

    /// <summary>§7 <c>GET /stores</c>: las filas <c>Waiting</c> de cada tienda del tenant; una tienda sin ninguna no aparece.</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountWaitingByConnectionAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// <c>GET /stores/{connectionId}/document-sources</c>: los nombres de atributo distintos (crudos, sin recortar) del payload de
    /// los <paramref name="recentOrders"/> pedidos más recientes de la tienda (<c>shopify_created_at</c>). Sin orden: lo pone
    /// <see cref="ShopifyDocumentSources.Options"/>.
    /// </summary>
    Task<IReadOnlyList<string>> ListAttributeKeysAsync(
        Guid tenantId, Guid connectionId, int recentOrders, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-10-26 D-C12: el recorrido de la historia previa. Las filas <c>Imported</c> con pedido (<c>qep_order_id</c>) de
    /// <b>todos</b> los tenants, por id y después de <paramref name="afterId"/> (<c>null</c>: desde el principio), hasta
    /// <paramref name="limit"/>. Sin tracking: sólo se leen. Va por la llave primaria; paginar por id no se salta ni repite filas
    /// aunque el recorrido tarde.
    /// </summary>
    Task<IReadOnlyList<ShopifyOrderMirror>> ListImportedAfterAsync(Guid? afterId, int limit, CancellationToken cancellationToken);

    /// <summary>Spec 2026-11-14 §6: la fila del espejo de un pedido de QEP, con tracking; <c>null</c> si el pedido no vino de
    /// Shopify. Va por <c>IX_shopify_orders_tenant_qep_order</c>.</summary>
    Task<ShopifyOrderMirror?> FindByQepOrderIdAsync(Guid tenantId, Guid qepOrderId, CancellationToken cancellationToken);

    /// <summary>Spec 2026-11-14 §6: las filas de una página de cambios, en una sola lectura y sin tracking. Las que no son del tenant
    /// no aparecen.</summary>
    Task<IReadOnlyList<ShopifyOrderMirror>> ListByIdsAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-17 (onboarding) §4.1, plan D11: las filas <c>Waiting</c> de la conexión agrupadas por motivo, con hasta 5
    /// SKU distintos no nulos de <c>wait_detail-&gt;'skus'</c> para <c>product_unmatched</c> (vacía para los demás). Con
    /// <paramref name="shopifyOrderIds"/> sólo esos pedidos; <c>null</c> son todos. Orden: cantidad descendente y luego motivo
    /// ordinal. Siempre filtra por tenant y conexión.
    /// </summary>
    Task<IReadOnlyList<ShopifyWaitingGroup>> SummarizeWaitingAsync(
        Guid tenantId, Guid connectionId, IReadOnlyCollection<long>? shopifyOrderIds, CancellationToken cancellationToken);

    /// <summary>Spec 2026-11-17 (onboarding) §7: los pedidos de la conexión importados desde <paramref name="since"/>
    /// (<c>imported_at &gt;= since</c>), para la cabecera del asistente.</summary>
    Task<int> CountImportedSinceAsync(Guid tenantId, Guid connectionId, DateTimeOffset since, CancellationToken cancellationToken);
}

/// <summary>Los pedidos en espera de una tienda por un motivo. <see cref="Sample"/>: hasta 5 SKU para
/// <c>product_unmatched</c>; <c>[]</c> para los demás.</summary>
public sealed record ShopifyWaitingGroup(string Reason, int Count, IReadOnlyList<string> Sample);

/// <summary>Spec 2026-11-14 §3 y §6: los cambios de Shopify (<c>shopify.order_edits</c>). Con tracking salvo las listas; lo
/// agregado commitea con <see cref="IShopifyUnitOfWork"/>. Todo método recibe <c>tenantId</c>.</summary>
public interface IShopifyOrderEditRepository
{
    /// <summary>El cambio pendiente o bloqueado de la fila, si hay (a lo sumo uno).</summary>
    Task<ShopifyOrderEdit?> FindOpenAsync(Guid tenantId, Guid mirrorOrderId, CancellationToken cancellationToken);

    Task<ShopifyOrderEdit?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Los cambios de la fila en todos los estados, los más nuevos primero.</summary>
    Task<IReadOnlyList<ShopifyOrderEdit>> ListByMirrorAsync(Guid tenantId, Guid mirrorOrderId, CancellationToken cancellationToken);

    /// <summary>«Cambios por revisar»: los de esos estados (y de esa tienda, si viene), los más nuevos primero, y el total.</summary>
    Task<(IReadOnlyList<ShopifyOrderEdit> Items, int Total)> SearchAsync(
        Guid tenantId,
        IReadOnlyCollection<ShopifyOrderEditStatus> statuses,
        Guid? connectionId,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>El contador del resumen: los <c>Pending</c> más los <c>Blocked</c>.</summary>
    Task<int> CountToReviewAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(ShopifyOrderEdit edit);
}

/// <summary>Spec 2026-11-14 §5: los envíos a Shopify (<c>shopify.order_pushes</c>). Con tracking; lo agregado commitea con
/// <see cref="IShopifyUnitOfWork"/>, que traduce el índice único del pendiente (<c>IX_order_pushes_mirror_pending</c>) a
/// <c>concurrency.conflict</c>.</summary>
public interface IShopifyOrderPushRepository
{
    /// <summary>El envío abierto de la fila (<c>Pending</c> o <c>Held</c>), si hay (a lo sumo uno).</summary>
    Task<ShopifyOrderPush?> FindOpenAsync(Guid tenantId, Guid mirrorOrderId, CancellationToken cancellationToken);

    /// <summary>Owner 2026-11-14: cuántos envíos retenidos tiene cada conexión del tenant (las que no tienen, no salen).</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountHeldByConnectionAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Owner 2026-11-14: suelta todos los envíos retenidos de una conexión del tenant en una sentencia que se confirma en el
    /// acto (<c>Pending</c> desde cero y versión nueva, como <see cref="ShopifyOrderPush.Release"/>). Devuelve cuántos.</summary>
    Task<int> ReleaseHeldAsync(Guid tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>El último envío de la fila, en cualquier estado (lo muestra el detalle del pedido).</summary>
    Task<ShopifyOrderPush?> FindLatestAsync(Guid tenantId, Guid mirrorOrderId, CancellationToken cancellationToken);

    /// <summary>Por id, sin tenant: lo usa el worker, que corre fuera de un request.</summary>
    Task<ShopifyOrderPush?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    void Add(ShopifyOrderPush push);
}

/// <summary>
/// Spec 2026-11-14 §5: la cola del worker de envíos, por SQL. Como <see cref="IShopifyCityCorrectionJobQueue"/>, cada método es una
/// sentencia que se confirma en el acto, <b>fuera</b> del tracker, y ninguno sube la versión del envío: el reclamo no puede esperar
/// al guardado (otra réplica lo tomaría a la vez), y una corrección que se fusiona con el pendiente mientras se manda no tiene que
/// chocar con él.
/// </summary>
#pragma warning disable CA1711
public interface IShopifyOrderPushQueue
#pragma warning restore CA1711
{
    /// <summary>Los <c>Pending</c> sin lease o con el lease vencido, los más viejos primero, hasta <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Guid>> ListPendingAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>Toma el envío (un solo ganador entre réplicas): suma un intento, le pone el lease de envío en vuelo (holgado frente
    /// a una llamada a Shopify, para que otra réplica no lo reclame a mitad) y marca <c>updated_at</c>. Devuelve el número de
    /// intento, o <c>null</c> si ya no está <c>Pending</c> o alguien tiene el lease.</summary>
    Task<int?> TryClaimAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Después de un intento que hay que repetir, el envío vuelve a estar disponible en <paramref name="until"/> (la
    /// espera de la escalera o el <c>Retry-After</c> de Shopify), si sigue <c>Pending</c>.</summary>
    Task ScheduleRetryAsync(Guid id, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>Lo cierra <c>Failed</c> con <paramref name="code"/>, si sigue <c>Pending</c>.</summary>
    Task MarkFailedAsync(Guid id, DateTimeOffset now, string code, CancellationToken cancellationToken);
}

/// <summary>Spec 2026-10-26 §5: las huellas de los sinónimos (<c>shopify.city_corrections</c>). Con tracking; lo agregado commitea
/// con <see cref="IShopifyUnitOfWork"/>, que traduce el índice único <c>(sinónimo, destino, id)</c> a <c>concurrency.conflict</c>.</summary>
public interface IShopifyCityCorrectionRepository
{
    Task<ShopifyCityCorrection?> FindAsync(
        Guid tenantId, Guid synonymId, ShopifyCityCorrectionTarget target, Guid targetId, CancellationToken cancellationToken);

    /// <summary>Por id, sin tenant: la usa el trabajo de corrección, que corre fuera de un request (SC-08).</summary>
    Task<ShopifyCityCorrection?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    void Add(ShopifyCityCorrection correction);

    /// <summary>§4.6 y O8: las huellas de un sinónimo, de los dos orígenes y de <b>todos</b> los tenants (el sinónimo es de
    /// plataforma), sin tracking y en orden de id: la siembra del evento <c>corrected</c> sólo las lee. Va por
    /// <c>IX_city_corrections_synonym_target</c>.</summary>
    Task<IReadOnlyList<ShopifyCityCorrection>> ListBySynonymAsync(Guid synonymId, CancellationToken cancellationToken);
}

/// <summary>Spec 2026-10-26 D-C6: los trabajos de corrección (<c>shopify.city_correction_jobs</c>). Con tracking; lo agregado
/// commitea con <see cref="IShopifyUnitOfWork"/>. Sin tenant: el worker corre fuera de un request y el trabajo lleva el suyo.</summary>
public interface IShopifyCityCorrectionJobRepository
{
    Task<ShopifyCityCorrectionJob?> FindAsync(Guid id, CancellationToken cancellationToken);

    void Add(ShopifyCityCorrectionJob job);

    /// <summary>¿Hay ya un trabajo <c>Resolve</c> de ese sinónimo para ese pedido o cliente, en cualquier estado, guardado o recién
    /// agregado? El índice único (mensaje, destino, id) no frena a los que se siembran sin mensaje (el importador y el recorrido).</summary>
    Task<bool> ResolveExistsAsync(
        Guid tenantId, Guid synonymId, ShopifyCityCorrectionTarget target, Guid targetId, CancellationToken cancellationToken);

    /// <summary>Toma la fila del trabajo (<c>FOR UPDATE</c>) dentro de la transacción abierta y dice si sigue <c>Pending</c>. Con
    /// el lease vencido, otra réplica puede reclamar un trabajo que todavía corre: su reclamo espera esta fila, y al soltarla ve el
    /// trabajo terminado. Si aun así llegan dos al mismo, el segundo encuentra <c>false</c> y no escribe nada.</summary>
    Task<bool> LockIfPendingAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Spec 2026-10-26 D-C6: la cola del worker que corrige, por SQL. Como <see cref="IShopifyReconcileLeases"/>, cada método es una
/// sentencia que se confirma en el acto, <b>fuera</b> del tracker: el reclamo no puede esperar al guardado del trabajo (otra réplica
/// lo tomaría a la vez), y el <c>Failed</c> se escribe justo cuando el procesador lanzó y su unidad de trabajo no se guarda.
/// </summary>
// CA1711: el analizador asume que «Queue» implica heredar de System.Collections.Queue; acá es el sustantivo del plan, como
// IExportJobQueue de Quotations: falso positivo.
#pragma warning disable CA1711
public interface IShopifyCityCorrectionJobQueue
#pragma warning restore CA1711
{
    /// <summary>Los <c>Pending</c> sin lease o con el lease vencido, los más viejos primero, hasta <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Guid>> ListPendingAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>Toma el trabajo (un solo ganador entre réplicas), suma un intento y le pone el lease de ese intento. Devuelve el
    /// número de intento, o <c>null</c> si ya no está <c>Pending</c> o alguien tiene el lease.</summary>
    Task<int?> TryClaimAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Lo cierra <c>Failed</c> con <paramref name="lastError"/>, si sigue <c>Pending</c>.</summary>
    Task MarkFailedAsync(Guid id, DateTimeOffset now, string lastError, CancellationToken cancellationToken);

    /// <summary>N1: anota en la fila la ciudad que pide este intento, <b>antes</b> de llamar al escritor y en su propia sentencia
    /// (fuera de toda transacción): si el proceso cae después de que Customers o Quotations confirmen, el reintento sabe que esa
    /// ciudad la pidió el trabajo. Devuelve todas las que pidió hasta ahora, ésta incluida.</summary>
    Task<IReadOnlyList<Guid>> RecordRequestedCityAsync(Guid id, Guid cityId, CancellationToken cancellationToken);
}

/// <summary>
/// Spec 2026-10-26 D-C6 y S6: lo que la consola del operador le hace a los trabajos de un sinónimo. Una sentencia que se
/// confirma en el acto, fuera del tracker, como <see cref="IShopifyCityCorrectionJobQueue"/>.
/// </summary>
public interface IShopifyCityCorrectionJobs
{
    /// <summary><c>Failed</c> → <c>Pending</c>, con los intentos en cero y sin lease, error ni cierre, para los trabajos del
    /// sinónimo (<paramref name="synonymId"/> es una referencia blanda a <c>geography.city_synonyms</c>). Conserva las ciudades
    /// que pidió cada intento (<c>requested_city_ids</c>): el reintento las necesita para reconocer su propio trabajo. Devuelve
    /// cuántos pasó.</summary>
    Task<int> RetryFailedAsync(Guid synonymId, CancellationToken cancellationToken);
}

/// <summary>El filtro de la bandeja (§7). <see cref="States"/> vacío es cualquier estado («con avisos» sin
/// <c>state</c>, BFF: así la lista cierra con <c>summary.withWarnings</c>); el handler pone <c>Waiting</c> cuando no hay <c>state</c> ni <c>withWarnings</c>. <see cref="WithWarnings"/>
/// deja sólo las filas con avisos <b>sin revisar</b>.</summary>
public sealed record ShopifyOrderFilter(
    IReadOnlyCollection<ShopifyImportState> States, Guid? ConnectionId, bool WithWarnings, bool CancelledAfterInvoice = false);

/// <summary>Los contadores del resumen (§7), como los arma la base.</summary>
public sealed record ShopifyOrderCounts(int Waiting, int WithWarnings, int CancelledAfterInvoice, int ImportedToday);

/// <summary>Una fila en espera como la reintenta la conciliación: el pedido y su último snapshot normalizado (§5.4).</summary>
public sealed record ShopifyWaitingOrder(long ShopifyOrderId, string Payload);

/// <summary>
/// §5.3: el lease de la conciliación y su ventana en <c>shopify.stores</c>. Cada método es un <c>UPDATE</c> que se confirma en el
/// acto, <b>fuera</b> del tracker de la unidad de trabajo: el importador hace un <c>SaveChanges</c> a mitad de camino (D-S24) que
/// confirmaría cualquier cambio rastreado, y un lease pendiente ahí se soltaría o se tomaría cuando no toca. Tampoco sube la
/// <c>version</c> de la tienda: es el <c>If-Match</c> del <c>PUT</c> y nada de esto lo edita el usuario.
/// </summary>
public interface IShopifyReconcileLeases
{
    /// <summary>El <c>reconcile_lease_until</c> que quedó, que es la prueba de que el lease es de esta corrida; <c>null</c> si la
    /// fila no existe o si otra corrida tiene un lease vigente.</summary>
    Task<DateTimeOffset?> TryAcquireAsync(Guid tenantId, Guid connectionId, TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>Suelta el lease sólo si sigue siendo el que tomó esta corrida (<paramref name="leaseUntil"/>): pasado su vencimiento
    /// otra corrida pudo tomarlo, y soltárselo la dejaría solaparse con una tercera.</summary>
    Task ReleaseAsync(Guid tenantId, Guid connectionId, DateTimeOffset leaseUntil, CancellationToken cancellationToken);

    /// <summary>Mueve <c>last_reconciled_at</c>: la próxima corrida trae desde ahí menos el solape. Nunca lo retrocede: una marca más
    /// vieja que la guardada (una corrida manual con historial, o la de un pedido fallido) no la pisa.</summary>
    Task RecordReconciledAsync(Guid tenantId, Guid connectionId, DateTimeOffset reconciledAt, CancellationToken cancellationToken);
}

/// <summary>§5.2: el cuerpo REST de un webhook <c>orders/*</c> a <see cref="ShopifyOrderSnapshot"/>. El parser vive en
/// Infrastructure (lee <c>JsonElement</c>); un cuerpo que no sabe leer lanza <see cref="ShopifyPayloadException"/>.</summary>
public interface IShopifyOrderPayloadParser
{
    ShopifyOrderSnapshot ParseRest(string payloadJson);
}
