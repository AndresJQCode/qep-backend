using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Una página de detenciones, con lo que quedó fuera del filtro ya contado.</summary>
public sealed record InventoryEventStopPage(IReadOnlyList<InventoryEventStop> Items, int TotalCount);

/// <summary>Cuántas detenciones hay en cada estado del tenant, aunque el filtro de la lista sólo muestre uno.</summary>
public sealed record InventoryEventStopCounts(int Stopped, int Retried, int Discarded);

/// <summary>El mensaje del outbox que se detuvo: su payload, para listar qué líneas no se aplicaron.</summary>
public sealed record InventoryEventPayload(string EventName, string PayloadJson, DateTimeOffset OccurredAt);

/// <summary>
/// Spec 2026-11-28 §3: la bandeja de eventos de inventario detenidos y las dos acciones sobre el mensaje. Todo se acota al tenant. Reintentar
/// y descartar tocan el inbox del consumidor (<c>wms.inbox_messages</c>) con SQL propio de Infrastructure, que es quien conoce el
/// consumidor y su reclamo; las filas de detención sí viajan como entidades y las guarda la unidad de trabajo del handler.
/// </summary>
public interface IInventoryEventStops
{
    /// <summary>Rastreada: las acciones la cambian.</summary>
    Task<InventoryEventStop?> FindAsync(Guid tenantId, Guid stopId, CancellationToken cancellationToken);

    /// <summary>Las <c>Stopped</c> primero y, dentro de cada grupo, las más recientes primero. Sin rastreo.</summary>
    Task<InventoryEventStopPage> ListAsync(
        Guid tenantId, InventoryEventStopStatus? status, int page, int pageSize, CancellationToken cancellationToken);

    Task<InventoryEventStopCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Todas las detenciones de un mensaje, la más vieja primero. Sin rastreo.</summary>
    Task<IReadOnlyList<InventoryEventStop>> HistoryAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken);

    /// <summary>El payload del mensaje, o <c>null</c> si el outbox ya no lo conserva.</summary>
    Task<InventoryEventPayload?> FindPayloadAsync(Guid messageId, CancellationToken cancellationToken);

    /// <summary>Devuelve el mensaje al consumidor: cero intentos y reclamable ya. Dentro de la transacción de quien llama.</summary>
    Task ReleaseMessageAsync(Guid messageId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Marca el mensaje procesado sin efecto: la puerta por documento deja pasar a los siguientes. Dentro de la transacción de
    /// quien llama.</summary>
    Task DiscardMessageAsync(Guid messageId, DateTimeOffset now, CancellationToken cancellationToken);
}
