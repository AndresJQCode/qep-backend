using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

public sealed record IncidentPage(IReadOnlyList<Incident> Items, int TotalCount);

/// <summary>Lo que hace falta de una novedad para saber quién participó en ella.</summary>
/// <param name="WasRecounted">Su conteo quedó viejo y otro <c>Count</c> lo rehízo.</param>
/// <param name="RecountWasCancelled">Ese <c>Count</c> se canceló: el que se abra después no la trae enlazada.</param>
public sealed record CountTrace(
    Guid ReportedBy, Guid? AdjustmentId, Guid? SourceTaskId, bool WasRecounted, bool RecountWasCancelled);

/// <summary>Una diferencia de conteo todavía sin cerrar: la clave contada, lo que vio, el ajuste que la sigue y la fecha física con
/// la que ese ajuste se contabilizaría.</summary>
public sealed record OpenCountVariance(
    StockKey Key,
    decimal ExpectedQty,
    decimal ActualQty,
    Guid AdjustmentId,
    string AdjustmentNumber,
    DateTimeOffset? AdjustmentOccurredAt);

public interface IIncidentRepository
{
    void Add(Incident incident);

    /// <summary>Con evidencia y eventos, rastreada: las transiciones del supervisor la cambian y agregan eventos.</summary>
    Task<Incident?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, las más recientes primero. Los filtros nulos no filtran.</summary>
    Task<IncidentPage> ListAsync(
        Guid tenantId,
        Guid? warehouseId,
        IncidentStatus? status,
        IncidentType? type,
        Guid? inboundDocumentId,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Las novedades <c>Open</c> e <c>InReview</c> de la bodega: lo que el tablero de tareas cuenta.</summary>
    Task<int> CountOpenAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Cuántas novedades <c>Open</c> o <c>InReview</c> de esos tipos tiene el documento de entrada: <c>close</c> se bloquea con
    /// una <c>LotMissing</c> o una <c>LateCount</c> abiertas (spec T3a §12 B3).</summary>
    Task<int> CountOpenByInboundAsync(
        Guid tenantId, Guid inboundDocumentId, IReadOnlyCollection<IncidentType> types, CancellationToken cancellationToken);

    /// <summary>Con evidencia y eventos, sin rastreo: la ficha.</summary>
    Task<Incident?> GetWithEventsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Si esa Idempotency-Key ya dejó una novedad (deduplicar SyncConflict). Se llama bajo el lock del operario.</summary>
    Task<bool> ExistsWithOperationKeyAsync(Guid tenantId, string operationKey, CancellationToken cancellationToken);

    /// <summary>Spec T7 §5.5: las novedades que nacieron de una tarea (<c>source_task_id</c>), sin rastreo y sin hijos, en cualquier estado.</summary>
    Task<IReadOnlyList<Incident>> ListBySourceTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Spec T7 §5.10: la novedad que esa tarea corrige (<c>follow_up_task_id</c>), rastreada con sus eventos; <c>null</c> si no hay.</summary>
    Task<Incident?> FindByFollowUpTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Spec T7 §5.4 «Cierre del <c>Pack</c>» y §5.10: los ids de las <c>WrongItemPicked</c> abiertas (<c>Open</c> o <c>InReview</c>) que nacieron
    /// de una tarea de ese pedido de salida (el <c>Pick</c> de origen), sin rastreo: bloquean el <c>finish</c> de su <c>Pack</c>.</summary>
    Task<IReadOnlyList<Guid>> ListOpenWrongItemsOfOrderAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken);

    /// <summary>Las novedades <c>Open</c> e <c>InReview</c> que ese <c>Count</c> verifica, rastreadas con sus eventos: cuando el
    /// conteo se cierra, el hook las resuelve o las desenlaza.</summary>
    Task<IReadOnlyList<Incident>> ListOpenVerifiedByAsync(Guid tenantId, Guid countTaskId, CancellationToken cancellationToken);

    /// <summary>Todas las novedades que ese <c>Count</c> verifica (<c>verification_task_id</c>), en cualquier estado, rastreadas con sus
    /// eventos: cuando el saldo cambia desde el conteo, se enlazan al conteo nuevo.</summary>
    Task<IReadOnlyList<Incident>> ListVerifiedByAsync(Guid tenantId, Guid countTaskId, CancellationToken cancellationToken);

    /// <summary>Las <c>CountVariance</c> que ese <c>Count</c> rehace (<c>recount_task_id</c>), rastreadas: si él también queda viejo, pasan
    /// al siguiente.</summary>
    Task<IReadOnlyList<Incident>> ListRecountedByAsync(Guid tenantId, Guid countTaskId, CancellationToken cancellationToken);

    /// <summary>Lo de las <c>CountVariance</c> que ese <c>Count</c> rehace, sin rastreo.</summary>
    Task<IReadOnlyList<CountTrace>> ListTracesOfRecountAsync(Guid tenantId, Guid countTaskId, CancellationToken cancellationToken);

    /// <summary>Lo de toda novedad de esa clave, en cualquier estado y sin límite de fecha, sin rastreo: mismo dueño, ubicación y variante,
    /// estado en <paramref name="statuses"/> (sin estado cuenta como <c>Available</c>) y el mismo lote o ninguno. Una clave sin lote las
    /// toma de cualquiera.</summary>
    Task<IReadOnlyList<CountTrace>> ListTracesOfKeyAsync(
        Guid tenantId, StockKey key, IReadOnlyCollection<StockStatus> statuses, CancellationToken cancellationToken);

    /// <summary>La <c>CountVariance</c> que ese ajuste cierra, rastreada con sus eventos; <c>null</c> si el ajuste no nació de un
    /// conteo.</summary>
    Task<Incident?> FindByAdjustmentAsync(Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken);

    /// <summary>Las <c>CountVariance</c> <c>Open</c> o <c>InReview</c> de esas variantes que tienen ajuste, con su número, sin rastreo:
    /// el conteo por RFID no propone otra vez la misma diferencia.</summary>
    Task<IReadOnlyList<OpenCountVariance>> ListOpenCountVariancesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>Las membresías (sin repetir) que reportaron una novedad que ese <c>Count</c> verifica (<c>verification_task_id</c>), en
    /// cualquier estado y con o sin padre: ninguna puede aprobar el ajuste de su <c>CountVariance</c> (DA-47). No se deriva de las
    /// hijas de la <c>CountVariance</c>: una novedad que el supervisor aceptó a mano antes de que el conteo cerrara no es hija de nadie,
    /// y su reportante aprobaría el ajuste que él mismo provocó.</summary>
    Task<IReadOnlyList<Guid>> ListReportersVerifiedByAsync(Guid tenantId, Guid countTaskId, CancellationToken cancellationToken);

    /// <summary>Si esa membresía reportó alguna novedad que ese <c>Count</c> verifica (<c>verification_task_id</c>), en cualquier
    /// estado: nadie cuenta el conteo de una novedad que reportó (decisión del owner, 2026-11-27). Sin rastreo.</summary>
    Task<bool> HasReportedVerifiedByAsync(Guid tenantId, Guid countTaskId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Los bins que se reportaron llenos (<c>LocationFull</c>) para esa línea de tarea, sin repetir y en cualquier estado de la
    /// novedad: el almacenamiento dirigido no los vuelve a sugerir (spec T4 §5.5). No hay columna aparte: se lee del sujeto de las
    /// novedades. Sin rastreo.</summary>
    Task<IReadOnlyList<Guid>> ListFullLocationsOfLineAsync(Guid tenantId, Guid taskLineId, CancellationToken cancellationToken);

    /// <summary>Spec T4b §5.2 punto 4 y §6.3 (<c>openIncidentCount</c>): los ids de las novedades de recepción (<see cref="IncidentCatalog.IsReceiving"/>)
    /// <c>Open</c> o <c>InReview</c> de cada una de esas placas, leídos de la base y sin rastreo. La placa sin ninguna no viene.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>>> ListOpenReceivingIdsByHandlingUnitAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken);

    /// <summary><c>NOV-{yyyyMMdd}-{NNNN}</c> por tenant y día, con lock bloqueante <c>incident-seq:{tenant}</c> de transacción; exige la
    /// transacción de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>.</summary>
    Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken);

    /// <summary>Los siguientes <paramref name="count"/> números, con un solo lock: <see cref="NextNumberAsync"/> cuenta filas de la
    /// base, así que dos llamadas sin guardar en medio darían el mismo. Exige la misma transacción.</summary>
    Task<IReadOnlyList<string>> NextNumbersAsync(Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken);
}
