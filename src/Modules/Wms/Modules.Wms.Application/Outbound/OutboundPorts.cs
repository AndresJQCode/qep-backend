using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;

namespace Modules.Wms.Application;

public interface IOutboundOrderRepository
{
    void Add(OutboundOrder order);

    /// <summary>Rastreado, con líneas.</summary>
    Task<OutboundOrder?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, con líneas: para leer.</summary>
    Task<OutboundOrder?> FindUntrackedAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>El id del pedido de Quotations de un pedido de salida (sin rastreo): lo necesita quien va a tomar el candado del documento
    /// antes de cargar el pedido de salida.</summary>
    Task<Guid?> FindSourceOrderIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>El número (<c>OrderNumber</c>) de cada pedido de salida pedido, sin rastreo y sin líneas, por lote: id del pedido de salida →
    /// número. Los ids que no existen en el tenant no aparecen. Lo usa la composición de tareas para no leer un pedido por tarea.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindOrderNumbersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>T6 §6.3: sólo el estado de un pedido de salida (el rastreado si esta transacción lo cargó), sin líneas. Lo usa la ficha de un
    /// <c>Pick</c> para decir a qué se entrega. <c>null</c> si no existe en el tenant.</summary>
    Task<OutboundOrderStatus?> FindStatusAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>El pedido de salida no cancelado de un pedido de Quotations, rastreado y con líneas.</summary>
    Task<OutboundOrder?> FindActiveByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, con líneas, el más reciente primero (<c>released_at DESC, id DESC</c>). <paramref name="search"/> mira el número del
    /// pedido y el nombre del cliente.</summary>
    Task<(IReadOnlyList<OutboundOrder> Items, int Total)> ListAsync(
        Guid tenantId,
        Guid? warehouseId,
        OutboundOrderStatus? status,
        string? source,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Spec T8 §5.2: los pedidos de salida <c>Short</c> de esa bodega y ese dueño con alguna línea <c>Short</c> de esas variantes, sin rastreo
    /// ni bloqueo. Quien los va a cambiar toma el candado de cada documento y los relee.</summary>
    Task<IReadOnlyList<CrossDockCandidate>> ListCrossDockCandidatesAsync(
        Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}

/// <summary>Un pedido de salida que podría recibir lo cruzado: su id y el del pedido de Quotations, que es la clave de su candado.</summary>
public sealed record CrossDockCandidate(Guid OutboundOrderId, Guid OrderId);

public interface IOutboundRuleRepository
{
    void Add(OutboundRule rule);

    /// <summary>Sin rastreo. <c>null</c> si la fuente no tiene fila: vale <c>Manual</c>/<c>Supervisor</c>.</summary>
    Task<OutboundRule?> FindAsync(Guid tenantId, string source, CancellationToken cancellationToken);

    /// <summary>Con rastreo, para cambiarla.</summary>
    Task<OutboundRule?> FindForUpdateAsync(Guid tenantId, string source, CancellationToken cancellationToken);

    Task<IReadOnlyList<OutboundRule>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>Las asignaciones por ubicación del pedido (<c>reservations</c> con <c>location_id</c>): el segundo nivel de la reserva
/// (spec T5 §5.3). Quien las escribe en el saldo es el ledger; esto sólo lleva las filas.</summary>
public interface IOutboundReservations
{
    void AddLocated(Reservation reservation);

    /// <summary>Las asignaciones abiertas del pedido, rastreadas: se cierran al cancelar.</summary>
    Task<IReadOnlyList<Reservation>> ListOpenLocatedAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>Las asignaciones abiertas de estos pedidos, sin rastreo, para componer la ficha. Incluye las agregadas en esta transacción y
    /// ya enviadas.</summary>
    Task<IReadOnlyList<Reservation>> ListOpenLocatedForDisplayAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);

    /// <summary>Esas asignaciones, <b>rastreadas</b> y por id, incluso las que esta transacción acaba de agregar (el ledger parte una asignación
    /// que viaja a medias y deja la fila nueva sin enviar). Las que no existen en el tenant no vienen.</summary>
    Task<IReadOnlyDictionary<Guid, Reservation>> GetManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> reservationIds, CancellationToken cancellationToken);

    /// <summary>De esas asignaciones, las que una línea abierta de un <c>Replenish</c> abierto va a mover: están en la reserva esperando la
    /// reposición (<c>Kind = Reserve</c> en la ficha del pedido). Las líneas de un <c>Pick</c> no cuentan (T6, V-10): también apuntan a
    /// asignaciones, pero en picking.</summary>
    Task<IReadOnlySet<Guid>> ListAwaitingReplenishmentAsync(
        Guid tenantId, IReadOnlyCollection<Guid> reservationIds, CancellationToken cancellationToken);

    /// <summary>Con cuántas placas salió cada pedido despachado: las placas distintas de sus reservas <c>Consumed</c> (el despacho consume cada
    /// reserva con su placa). Se llama con el id del pedido de <b>Quotations</b> (<c>demand_id</c>) y sólo de pedidos <c>Shipped</c>: un pedido
    /// de salida cancelado puede compartirlo con su reemplazo. Una consulta para todos; el que no tiene placas no viene.</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountDispatchedUnitsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);
}

/// <summary>La liberación automática por regla (spec T5 §5.1, §6.2, D-4). El aplicador del inventario básico la llama justo después de reservar, en
/// la misma transacción y bajo el mismo candado del documento.</summary>
public interface IOutboundAutoRelease
{
    /// <summary>Si la regla de la fuente del pedido es <c>Auto</c> y hay una bodega que la reciba, libera el pedido a la bodega con el sistema de actor
    /// y, si la regla de asignación es <c>Rules</c>, lo asigna. <paramref name="state"/> ya está <c>Reserved</c>. <b>Nunca lanza por algo del
    /// pedido o de la regla</b> (sin líneas físicas, bodega inactiva, asignación en disputa): el pedido queda reservado o <c>Pending</c> y el
    /// supervisor lo resuelve; sólo una falla de infraestructura sube y reintenta el mensaje. Devuelve si liberó.</summary>
    Task<bool> TryReleaseAsync(ParsedInventoryEvent evt, DocumentStockState state, CancellationToken cancellationToken);
}

/// <summary>La anulación del pedido que llega de Quotations (spec T5 §5.8, D-15). El aplicador del inventario básico la llama cuando el pedido ya
/// está en el pedido de salida, bajo el candado <c>inventory-document:Order:{id}</c> y dentro de su transacción.</summary>
public interface IOutboundCancellation
{
    /// <summary>Cancela el pedido de salida no cancelado de ese pedido de Quotations, con el sistema como actor: libera todo lo apartado y la
    /// demanda restante y deja la fila del inventario básico en <c>Released</c>. Si no hay pedido de salida, sólo cierra la demanda.</summary>
    Task CancelBySourceAsync(Guid tenantId, Guid orderId, string reason, CancellationToken cancellationToken);
}

/// <summary>Los saldos que la estrategia puede apartar para una variante: <b>sin bloquear</b>. Sólo stock <c>Available</c> suelto del
/// dueño, en ubicaciones físicas <c>Active</c> de la bodega, con <c>on_hand - reserved &gt; 0</c>: las de picking (<c>allows_picking</c>) y,
/// como segunda opción, las de reserva (<c>allows_storage</c> sin <c>allows_picking</c>), de donde sólo se repone (spec T5 §5.4, T5d).</summary>
public interface IPickCandidateReader
{
    /// <summary>El bin de picking al que repone un <c>Replenish</c> cada variante (spec T5 §5.5): primero uno con <c>allows_picking</c> que ya guarde
    /// stock <c>Available</c> de la variante (el de ruta menor), si no el de mejor <c>putaway_priority</c> (y ruta menor). La variante sin
    /// bin de picking alguno no viene en el resultado: ahí no hay a dónde reponer. La capacidad no se mira (T5 no la calcula).</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> FindPickingBinsAsync(
        Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, IReadOnlyList<AllocationCandidate>>> ReadAsync(
        Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}
