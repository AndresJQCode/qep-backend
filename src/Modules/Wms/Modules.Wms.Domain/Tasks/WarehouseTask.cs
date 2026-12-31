using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Domain.Tasks;

/// <summary>Una tarea de bodega (spec 2026-11-26 §6): una intención de mover mercancía, con sus líneas y su historia. Nunca mueve stock
/// por sí misma. Cada transición sube la versión, que es el token de concurrencia, y deja un evento.</summary>
public sealed class WarehouseTask
{
    public const int MaxLines = 100;
    public const int MinPriority = 1;
    public const int MaxPriority = 9;
    public const int NoteMaxLength = 500;
    public const int ReasonMaxLength = 500;
    public const int DeviceIdMaxLength = 64;

    private readonly List<WarehouseTaskLine> _lines = [];
    private readonly List<WarehouseTaskEvent> _events = [];

    private WarehouseTask()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    /// <summary>Un dueño por tarea: nunca se mezcla mercancía de dos clientes en un recorrido.</summary>
    public OwnerId OwnerId { get; private set; }

    public string Number { get; private set; } = string.Empty;

    public WarehouseTaskType Type { get; private set; }

    public WarehouseTaskStatus Status { get; private set; }

    public int Priority { get; private set; }

    public bool Urgent { get; private set; }

    public DateTimeOffset? DueAt { get; private set; }

    /// <summary>Desde cuándo está en el pool; alimenta el envejecimiento de la prioridad.</summary>
    public DateTimeOffset? ReleasedAt { get; private set; }

    public TaskSourceType SourceType { get; private set; }

    public Guid? SourceId { get; private set; }

    public string? Note { get; private set; }

    /// <summary>La membresía a la que el supervisor se la asignó.</summary>
    public Guid? AssignedMemberId { get; private set; }

    /// <summary>La membresía que la reclamó.</summary>
    public Guid? ClaimedByMemberId { get; private set; }

    public string? ClaimedDeviceId { get; private set; }

    /// <summary>Token de exclusión: cambia en cada reclamo.</summary>
    public Guid? LeaseToken { get; private set; }

    public DateTimeOffset? LeaseExpiresAt { get; private set; }

    /// <summary>Spec 2026-11-30 §5.4 (R4): hasta cuándo vale la oferta automática del motor. Sólo una tarea <c>Assigned</c> por el sistema la
    /// tiene; reclamarla la acepta y la borra, y cualquier asignación, retención o cierre la borra también (gana el supervisor).</summary>
    public DateTimeOffset? OfferExpiresAt { get; private set; }

    public DateTimeOffset? LastActivityAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public string? CancelReason { get; private set; }

    /// <summary>Por qué espera una tarea <see cref="WarehouseTaskStatus.Blocked"/>; <c>null</c> en cualquier otro estado (spec T5 §5.7).</summary>
    public TaskBlockedReason? BlockedReason { get; private set; }

    public long Version { get; private set; }

    public IReadOnlyList<WarehouseTaskLine> Lines => _lines;

    /// <summary>Sólo se agrega. Al cargar la tarea para cambiarla no vienen los anteriores.</summary>
    public IReadOnlyList<WarehouseTaskEvent> Events => _events;

    /// <summary>El <paramref name="number"/> lo asigna quien crea, dentro de la transacción que numera. Con <paramref name="publish"/>
    /// nace en el pool (o asignada); sin él, planeada.</summary>
    public static WarehouseTask CreateMove(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        int? priority,
        DateTimeOffset? dueAt,
        string? note,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid? assignTo,
        bool publish,
        Guid createdBy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);

        if (lines.Any(line => line.ToLocationId is null))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid, "Cada línea de un movimiento interno necesita una ubicación de destino.");
        }

        var task = NewTask(
            WarehouseTaskType.Move, tenantId, number, warehouse, owner, priority, dueAt, note, lines, assignTo, createdBy,
            TaskSourceType.Manual, null, now);

        // Publicar al crear no es otra transición: la tarea nace con la versión 1.
        if (publish)
        {
            task.Release(createdBy, now);
        }

        return task;
    }

    /// <summary>El conteo de verificación que genera el sistema: una novedad (spec §6.2 y §8.4) o un conteo por RFID que no cuadra
    /// (tarjeta 976). Nace publicado, sin asignado y del sistema (<see cref="CreatedBy"/> es <see cref="Guid.Empty"/>, y sus hechos de
    /// creación no llevan persona). <paramref name="sourceId"/> es lo que lo originó, según <paramref name="sourceType"/>. Cada línea es una clave sin destino con lo planeado en cero (<see cref="WarehouseTaskLine.CreateCount"/>).</summary>
    public static WarehouseTask CreateCount(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        TaskSourceType sourceType,
        Guid sourceId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);

        if (lines.Any(line => line.ToLocationId is not null || line.QuantityPlanned != 0))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "Cada línea de un conteo es una ubicación sin destino y con lo planeado en cero.");
        }

        var task = NewTask(
            WarehouseTaskType.Count, tenantId, number, warehouse, owner, null, null, null, lines, null, Guid.Empty, sourceType,
            sourceId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    /// <summary>El almacenamiento dirigido de lo recibido (spec T4 §5.1): nace publicado, sin asignado y del sistema
    /// (<see cref="CreatedBy"/> es <see cref="Guid.Empty"/>). Cada línea es lo recibido en el muelle (<c>Received</c>) sin destino: el
    /// servidor lo sugiere al reclamar (<see cref="SuggestDestinations"/>). <paramref name="sourceId"/> es la recepción o la novedad que
    /// dejó el stock en el muelle. El rescate de un supervisor (<c>POST /tasks/putaway</c>, D-8) lo crea con
    /// <paramref name="createdBy"/> (su membresía), <see cref="TaskSourceType.Manual"/>, sin origen y con su <paramref name="note"/>.</summary>
    public static WarehouseTask CreatePutaway(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        TaskSourceType sourceType,
        Guid? sourceId,
        DateTimeOffset now,
        Guid? createdBy = null,
        string? note = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);

        if (lines.Any(line => line.ToLocationId is not null || line.StockStatus != StockStatus.Received))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid,
                "Cada línea de un almacenamiento dirigido es lo recibido en el muelle (estado Received) y no trae destino.");
        }

        // Spec T4b §5.1: una placa, una tarea. La línea de placa no se mezcla con otras.
        if (lines.Count > 1 && lines.Any(line => line.IsHandlingUnitLine))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "El almacenamiento de una placa va solo: una placa, una tarea.");
        }

        var author = createdBy ?? Guid.Empty;
        var task = NewTask(
            WarehouseTaskType.Putaway, tenantId, number, warehouse, owner, null, null, note, lines, null, author, sourceType,
            sourceId, now);
        task.Release(author, now);
        return task;
    }

    /// <summary>La devolución a almacenamiento de lo que un pedido de salida tenía en empaque o en el carril (spec T7 §5.11, D-22): un
    /// <c>Putaway</c> publicado y del sistema, con el pedido como origen (toma su candado del documento). Cada línea es un saldo <c>Available</c> sin
    /// destino (<see cref="WarehouseTaskLine.CreateReturn"/>); el destino lo sugiere el servidor al reclamar, como en la recepción.</summary>
    public static WarehouseTask CreateReturnPutaway(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid outboundOrderId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);
        if (lines.Any(line => line.ToLocationId is not null || line.StockStatus != StockStatus.Available || line.VariantId is null))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "Cada línea de una devolución es un saldo disponible de una variante, sin destino.");
        }

        var task = NewTask(
            WarehouseTaskType.Putaway, tenantId, number, warehouse, owner, null, null, null, lines, null, Guid.Empty,
            TaskSourceType.OutboundOrder, outboundOrderId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    /// <summary>El reabastecimiento de un pedido de salida (spec T5 §5.5, D-6): una tarea por línea del pedido, nace publicada, sin
    /// asignado y del sistema (<see cref="CreatedBy"/> es <see cref="Guid.Empty"/>). Cada línea lleva de una ubicación de reserva al bin de
    /// picking que escogió la estrategia y apunta a la asignación que viaja con la mercancía (<see cref="WarehouseTaskLine.ReservationId"/>).
    /// <paramref name="outboundOrderId"/> es el pedido de salida (no el de Quotations).</summary>
    public static WarehouseTask CreateReplenish(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid outboundOrderId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);

        if (lines.Any(line => line.ToLocationId is null || line.ReservationId is null))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid,
                "Cada línea de un reabastecimiento lleva un destino de picking y la asignación que viaja con la mercancía.");
        }

        var task = NewTask(
            WarehouseTaskType.Replenish, tenantId, number, warehouse, owner, null, null, null, lines, null, Guid.Empty,
            TaskSourceType.OutboundOrder, outboundOrderId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    /// <summary>Una tarea que nace esperando a otras (spec T5 §5.7): <see cref="WarehouseTaskStatus.Blocked"/>, fuera del pool, con su
    /// motivo (el <c>CHECK</c> de la base lo exige). Es el dependiente de <c>task_dependencies</c>; quien la crea registra sus
    /// dependencias. Del sistema (<see cref="CreatedBy"/> es <see cref="Guid.Empty"/>). T5 la prueba con un dependiente de prueba y T6
    /// suma el <c>Pick</c>, el primero real.</summary>
    public static WarehouseTask CreateBlocked(
        WarehouseTaskType type,
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        TaskBlockedReason? reason,
        TaskSourceType sourceType,
        Guid? sourceId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);
        if (reason is not { } blockedReason)
        {
            throw new ArgumentNullException(nameof(reason), "A blocked task needs the reason it waits.");
        }

        if (type == WarehouseTaskType.Count)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "Un conteo no espera a otras tareas.");
        }

        var task = NewTask(type, tenantId, number, warehouse, owner, null, null, null, lines, null, Guid.Empty, sourceType, sourceId, now);
        task.EnterBlocked(blockedReason, null, now);
        return task;
    }

    /// <summary>El picking de un pedido de salida (spec T6 §5.6): nace publicado, sin asignado y del sistema (<see cref="CreatedBy"/> es
    /// <see cref="Guid.Empty"/>), con el vencimiento del pedido. Cada línea sale de un bin de picking sin destino (se escoge al entregar),
    /// <c>Available</c>, con la asignación que viaja con la mercancía. <paramref name="outboundOrderId"/> es el pedido de salida.</summary>
    public static WarehouseTask CreatePick(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid outboundOrderId,
        DateTimeOffset? dueAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);
        EnsurePickLines(lines);

        var task = NewTask(
            WarehouseTaskType.Pick, tenantId, number, warehouse, owner, null, dueAt, null, lines, null, Guid.Empty,
            TaskSourceType.OutboundOrder, outboundOrderId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    /// <summary>Spec T6 §5.6: agrega líneas a un <c>Pick</c> abierto (también en curso o en <c>NeedsRecovery</c>) a continuación de las
    /// que tiene. Sube la versión sin evento nuevo (como <c>location-full</c>): el supervisor con la ficha abierta recibe 412. El tope es
    /// <see cref="MaxLines"/>: lo que no cabe lo toma el siguiente <c>Pick</c>.</summary>
    public void AddPickLines(IReadOnlyList<WarehouseTaskLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Type != WarehouseTaskType.Pick)
        {
            throw new InvalidOperationException($"Task {Id} is not a pick: it takes no pick lines.");
        }

        EnsureOpen("add-pick-lines");
        if (lines.Count == 0 || _lines.Count + lines.Count > MaxLines)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, $"Una tarea lleva entre 1 y {MaxLines} líneas.");
        }

        EnsurePickLines(lines);
        var next = _lines.Count == 0 ? 0 : _lines.Max(line => line.Position) + 1;
        foreach (var line in lines)
        {
            line.Place(next++);
            _lines.Add(line);
        }

        Version++;
    }

    /// <summary>El empaque de un pedido de salida (spec T7 §5.4, D-6): nace publicado, sin asignado y del sistema (<see cref="CreatedBy"/> es
    /// <see cref="Guid.Empty"/>), con el vencimiento del pedido, cuando el pedido llega a <c>Picked</c>. Cada línea es una fila de asignación
    /// suelta del pedido en una estación de empaque (<see cref="WarehouseTaskLine.CreatePack"/>).</summary>
    public static WarehouseTask CreatePack(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid outboundOrderId,
        DateTimeOffset? dueAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);
        EnsurePackLines(lines);

        var task = NewTask(
            WarehouseTaskType.Pack, tenantId, number, warehouse, owner, null, dueAt, null, lines, null, Guid.Empty,
            TaskSourceType.OutboundOrder, outboundOrderId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    /// <summary>Spec T7 §5.4 (D-7): agrega líneas a un <c>Pack</c> abierto (también en curso) cuando llega mercancía nueva del pedido a empaque.
    /// Como <see cref="AddPickLines"/>: sube la versión sin evento y el tope es <see cref="MaxLines"/>.</summary>
    public void AddPackLines(IReadOnlyList<WarehouseTaskLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Type != WarehouseTaskType.Pack)
        {
            throw new InvalidOperationException($"Task {Id} is not a pack: it takes no pack lines.");
        }

        EnsureOpen("add-pack-lines");
        if (lines.Count == 0 || _lines.Count + lines.Count > MaxLines)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, $"Una tarea lleva entre 1 y {MaxLines} líneas.");
        }

        EnsurePackLines(lines);
        var next = _lines.Count == 0 ? 0 : _lines.Max(line => line.Position) + 1;
        foreach (var line in lines)
        {
            line.Place(next++);
            _lines.Add(line);
        }

        Version++;
    }

    /// <summary>El alistamiento de un pedido empacado (spec T7 §5.7): nace publicado, del sistema y con el vencimiento del pedido, cuando
    /// <c>finish</c> cierra el empaque. Una línea por placa <c>Active</c> (<see cref="WarehouseTaskLine.CreateStage"/>); el carril se escoge al
    /// confirmar.</summary>
    public static WarehouseTask CreateStage(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid outboundOrderId,
        DateTimeOffset? dueAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);
        if (lines.Any(line => line.HandlingUnitId is null || line.VariantId is not null || line.ToLocationId is not null))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "Cada línea de un alistamiento es una placa, sin variante ni destino: el carril se escoge al confirmar.");
        }

        var task = NewTask(
            WarehouseTaskType.Stage, tenantId, number, warehouse, owner, null, dueAt, null, lines, null, Guid.Empty,
            TaskSourceType.OutboundOrder, outboundOrderId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    /// <summary>La corrección de un producto equivocado (spec T7 §5.10, D-19): nace publicada, del sistema y con el vencimiento del pedido. Cada
    /// línea es un paso con su destino: devolver lo equivocado (sin asignación) y traer lo correcto (con la asignación que viaja con la mercancía).
    /// <paramref name="outboundOrderId"/> es el pedido de salida: así toma el candado del documento como las demás tareas del pedido.</summary>
    public static WarehouseTask CreateExchange(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid outboundOrderId,
        DateTimeOffset? dueAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);
        if (lines.Any(line => line.ToLocationId is null || line.VariantId is null || line.HandlingUnitId is not null))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "Cada línea de una corrección lleva una variante y su destino.");
        }

        var task = NewTask(
            WarehouseTaskType.Exchange, tenantId, number, warehouse, owner, null, dueAt, null, lines, null, Guid.Empty,
            TaskSourceType.OutboundOrder, outboundOrderId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    /// <summary>El cruce de una recepción hacia un pedido de salida corto (spec T8 §5.4): nace publicado, del sistema y con el vencimiento del
    /// pedido. Cada línea sale del muelle, <c>Available</c> y con la asignación que viaja con la mercancía, sin destino: la estación de empaque se
    /// escoge al confirmar. <paramref name="outboundOrderId"/> es el pedido de salida: así toma el candado del documento.</summary>
    public static WarehouseTask CreateCrossDock(
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid outboundOrderId,
        DateTimeOffset? dueAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        EnsureLineCount(lines);
        if (lines.Any(line => line.ToLocationId is not null || line.StockStatus != StockStatus.Available || line.ReservationId is null))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "Cada línea de un cruce sale del muelle, disponible, con su asignación y sin destino.");
        }

        var task = NewTask(
            WarehouseTaskType.CrossDock, tenantId, number, warehouse, owner, null, dueAt, null, lines, null, Guid.Empty,
            TaskSourceType.OutboundOrder, outboundOrderId, now);
        task.Release(Guid.Empty, now);
        return task;
    }

    private static void EnsurePackLines(IReadOnlyList<WarehouseTaskLine> lines)
    {
        if (lines.Any(line => line.ToLocationId != line.FromLocationId || line.StockStatus != StockStatus.Available || line.ReservationId is null))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "Cada línea de un empaque es una fila asignada y disponible en su estación, sin otro destino.");
        }
    }

    private static void EnsurePickLines(IReadOnlyList<WarehouseTaskLine> lines)
    {
        if (lines.Any(line => line.ToLocationId is not null || line.StockStatus != StockStatus.Available))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "Cada línea de un picking sale de un bin, disponible y sin destino: el destino se escoge al entregar.");
        }
    }

    /// <summary>Spec T6 §5.3: alguna línea tiene mercancía en <c>HANDLING</c> (tomada y no entregada). Una tarea así sólo está
    /// <c>InProgress</c>, <c>NeedsRecovery</c> o <c>Assigned</c> (tras reasignarla).</summary>
    public bool HasStockInHand => _lines.Exists(line => line.InHand > 0);

    /// <summary>Lo que la tarea tiene en <c>HANDLING</c>, sumado de sus líneas.</summary>
    public decimal QuantityInHand => _lines.Sum(line => line.InHand);

    /// <summary>Tras una toma o una confirmación parcial de una línea con asignación (un <c>Replenish</c> o un <c>Pick</c>, spec T6 §5.3),
    /// la línea pasa a la asignación que quedó en el origen (el ledger partió la fila: la original viajó con lo movido). No cambia la
    /// versión ni deja evento: la acción ya lo hizo. Una línea sin asignación lanza.</summary>
    public void FollowReservationRest(Guid lineId, Guid restReservationId) =>
        LineOf(lineId).FollowReservationRest(restReservationId);

    /// <summary>Guarda las ubicaciones que el servidor sugiere para una línea abierta (la primera pasa a ser su destino); vacío las borra.
    /// No cambia la versión ni deja evento: el llamador (el reclamo o una confirmación parcial) ya la subió, y una sugerencia no es una
    /// transición de la tarea.</summary>
    public void SuggestDestinations(Guid lineId, IReadOnlyList<LocationId> locations)
    {
        ArgumentNullException.ThrowIfNull(locations);
        if (Type != WarehouseTaskType.Putaway)
        {
            throw new InvalidOperationException($"Task {Id} is not a putaway: it takes no suggestions.");
        }

        if (locations.Count > PutawayRanker.MaxSuggestions)
        {
            throw new ArgumentException($"A line takes at most {PutawayRanker.MaxSuggestions} suggestions.", nameof(locations));
        }

        var line = LineOf(lineId);
        if (line.Status != TaskLineStatus.Open)
        {
            throw new TaskTransitionException(line.Status.ToString(), "suggest-destinations");
        }

        line.Suggest(locations);
    }

    // Lo que comparten todos los tipos al nacer: prioridad, nota, líneas colocadas en orden y el hecho de creación.
    private static WarehouseTask NewTask(
        WarehouseTaskType type,
        Guid tenantId,
        string number,
        WarehouseId warehouse,
        OwnerId owner,
        int? priority,
        DateTimeOffset? dueAt,
        string? note,
        IReadOnlyList<WarehouseTaskLine> lines,
        Guid? assignTo,
        Guid createdBy,
        TaskSourceType sourceType,
        Guid? sourceId,
        DateTimeOffset now)
    {
        var effectivePriority = priority ?? TaskTypePolicy.DefaultPriority(type);
        EnsurePriority(effectivePriority);

        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmedNote?.Length > NoteMaxLength)
        {
            throw new ArgumentException($"The note has at most {NoteMaxLength} characters.", nameof(note));
        }

        var task = new WarehouseTask
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            WarehouseId = warehouse,
            OwnerId = owner,
            Number = number,
            Type = type,
            Status = WarehouseTaskStatus.Planned,
            Priority = effectivePriority,
            DueAt = dueAt?.ToUniversalTime(),
            SourceType = sourceType,
            SourceId = sourceId,
            Note = trimmedNote,
            AssignedMemberId = assignTo,
            CreatedBy = createdBy,
            CreatedAt = now,
            Version = 1,
        };
        for (var index = 0; index < lines.Count; index++)
        {
            lines[index].Place(index);
            task._lines.Add(lines[index]);
        }

        task.Record(TaskEventKind.Created, createdBy == Guid.Empty ? null : createdBy, now);
        return task;
    }

    private static void EnsureLineCount(IReadOnlyList<WarehouseTaskLine> lines)
    {
        if (lines.Count is < 1 or > MaxLines)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, $"Una tarea lleva entre 1 y {MaxLines} líneas.");
        }
    }

    public WarehouseTaskLine? FindLine(Guid lineId) => _lines.Find(line => line.Id == lineId);

    /// <summary>
    /// Lo que el estado permite al supervisor, en el orden del contrato (G-7). No mira permisos: sin <c>wms.task.manage</c> la respuesta
    /// HTTP lo vacía. <c>WarehouseTaskAllowedActionsTests</c> amarra cada acción con la transición real, así que esta lista no se
    /// desalinea de <see cref="EnsureStatus"/>.
    /// </summary>
    public IReadOnlyList<TaskAction> AllowedActions()
    {
        if (Status is WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled)
        {
            return [];
        }

        // Una bloqueada espera a otras: no se publica, retiene, asigna ni desasigna; sí se cambia su prioridad o se cancela (spec T5 §5.7).
        if (Status == WarehouseTaskStatus.Blocked)
        {
            return _lines.Exists(line => line.Status == TaskLineStatus.Open)
                ? [TaskAction.ChangePriority, TaskAction.Cancel, TaskAction.CancelLine]
                : [TaskAction.ChangePriority, TaskAction.Cancel];
        }

        // T6 §5.3: con mercancía en la mano no se retiene, desasigna ni cancela (primero se recupera), y la línea que la tiene no se
        // cancela. Una NeedsRecovery sólo se reasigna, cambia de prioridad o cancela una línea sin nada en la mano.
        var inHand = HasStockInHand;
        var cancellableLine = _lines.Exists(line => line.Status == TaskLineStatus.Open && line.InHand == 0);
        if (Status == WarehouseTaskStatus.NeedsRecovery)
        {
            return cancellableLine
                ? [TaskAction.Assign, TaskAction.ChangePriority, TaskAction.CancelLine]
                : [TaskAction.Assign, TaskAction.ChangePriority];
        }

        var actions = new List<TaskAction>(7);
        if (Status == WarehouseTaskStatus.Planned)
        {
            actions.Add(TaskAction.Publish);
        }

        if (Status is WarehouseTaskStatus.Ready or WarehouseTaskStatus.Assigned && !inHand)
        {
            actions.Add(TaskAction.Hold);
        }

        actions.Add(TaskAction.Assign);

        // Una planeada sin asignado no tiene qué quitar; en curso no se desasigna, se reasigna.
        if (Status is WarehouseTaskStatus.Planned or WarehouseTaskStatus.Assigned && AssignedMemberId is not null && !inHand)
        {
            actions.Add(TaskAction.Unassign);
        }

        actions.Add(TaskAction.ChangePriority);
        if (!inHand)
        {
            actions.Add(TaskAction.Cancel);
        }

        if (cancellableLine)
        {
            actions.Add(TaskAction.CancelLine);
        }

        return actions;
    }

    public void Publish(Guid by, DateTimeOffset now)
    {
        EnsureStatus("publish", WarehouseTaskStatus.Planned);
        Release(by, now);
        Version++;
    }

    /// <summary>La saca del pool; conserva a quién está asignada y borra el reclamo que haya quedado de un lease vencido.</summary>
    public void Hold(Guid by, string? reason, DateTimeOffset now)
    {
        // Spec T6 §5.3: una NeedsRecovery siempre tiene mercancía en la mano; responde stock_in_hand, no invalid_transition.
        if (Status != WarehouseTaskStatus.NeedsRecovery)
        {
            EnsureStatus("hold", WarehouseTaskStatus.Ready, WarehouseTaskStatus.Assigned);
        }

        EnsureNoStockInHand();
        var detail = OptionalReason(reason);

        // B1: un reclamo que quedó de un lease vencido no sobrevive a la retención. Al publicar otra vez, una confirmación tardía de
        // antes ya no la reanuda ni conserva el token (DA-35).
        ClearClaim();
        OfferExpiresAt = null;
        Status = WarehouseTaskStatus.Planned;
        ReleasedAt = null;
        Version++;
        Record(TaskEventKind.Held, by, now, detail: detail);
    }

    /// <summary>Reasignar una tarea en curso exige motivo y revoca el lease de quien la tiene. Asignársela a otra persona también
    /// revoca el reclamo que haya quedado de un lease vencido: su confirmación tardía ya no la reanuda.</summary>
    public void Assign(Guid memberId, Guid by, string? reason, DateTimeOffset now)
    {
        EnsureOpen("assign");
        if (Status == WarehouseTaskStatus.Blocked)
        {
            throw new TaskTransitionException(Status.ToString(), "assign");
        }

        var inProgress = Status == WarehouseTaskStatus.InProgress;
        // T6 §5.3: reasignar una NeedsRecovery es la recuperación y pide motivo, como desde InProgress. A la misma persona conserva su
        // reclamo, y con él el token (DA-34); a otra lo borra.
        var detail = inProgress || Status == WarehouseTaskStatus.NeedsRecovery ? RequiredReason(reason) : OptionalReason(reason);
        if (inProgress || ClaimedByMemberId != memberId)
        {
            ClearClaim();
        }

        AssignedMemberId = memberId;
        // Spec 2026-11-30 §5.4: la asignación del supervisor gana a la oferta automática; el motor ya no la toca ni la vence.
        OfferExpiresAt = null;
        if (Status != WarehouseTaskStatus.Planned)
        {
            Status = WarehouseTaskStatus.Assigned;
        }

        Version++;
        Record(TaskEventKind.Assigned, by, now, detail: detail);
    }

    /// <summary>
    /// Spec 2026-11-30 §5.4 (R4): la oferta del motor. Una tarea <c>Ready</c> sin asignado queda <c>Assigned</c> al operario hasta
    /// <c>now + </c><see cref="AutoAssignmentPolicy.OfferTimeout"/>, con un hecho <c>Assigned</c> del sistema: la transición dispara sola el
    /// aviso de «te asignaron» (en vivo, campana y push), como cualquier asignación. El motor la revalida bajo el candado de la tarea antes.
    /// </summary>
    public void OfferTo(Guid memberId, DateTimeOffset now)
    {
        if (memberId == Guid.Empty)
        {
            throw new ArgumentException("An offer needs a member.", nameof(memberId));
        }

        EnsureStatus("offer", WarehouseTaskStatus.Ready);
        if (AssignedMemberId is not null)
        {
            throw new TaskTransitionException(Status.ToString(), "offer");
        }

        AssignedMemberId = memberId;
        Status = WarehouseTaskStatus.Assigned;
        OfferExpiresAt = now + AutoAssignmentPolicy.OfferTimeout;
        Version++;
        Record(TaskEventKind.Assigned, null, now);
    }

    /// <summary>
    /// Spec §5.4: la oferta vence (nadie la reclamó a tiempo) o se suelta (el operario dejó de estar disponible o perdió la señal). Vuelve
    /// al pool sin asignado y con su antigüedad, con un hecho <c>Unassigned</c> cuyo miembro es el operario que no la tomó y cuyo detalle
    /// dice por qué (<see cref="AutoAssignmentPolicy.OfferExpired"/> activa el enfriamiento de 15 min para él). Sin un <c>TaskEventKind</c>
    /// nuevo. Devuelve <c>false</c> si ya no hay oferta (la reclamó o la asignó un supervisor).
    /// </summary>
    public bool WithdrawOffer(DateTimeOffset now, string detail)
    {
        if (Status != WarehouseTaskStatus.Assigned || OfferExpiresAt is null || AssignedMemberId is not { } member)
        {
            return false;
        }

        AssignedMemberId = null;
        OfferExpiresAt = null;
        Status = WarehouseTaskStatus.Ready;
        Version++;
        Record(TaskEventKind.Unassigned, member, now, detail: detail);
        return true;
    }

    public void Unassign(Guid by, DateTimeOffset now)
    {
        // T6 §5.3: dejaría una tarea con mercancía en la mano fuera de la mano de alguien. Una NeedsRecovery siempre la tiene, así que
        // responde stock_in_hand antes que invalid_transition.
        if (Status != WarehouseTaskStatus.NeedsRecovery)
        {
            EnsureStatus("unassign", WarehouseTaskStatus.Planned, WarehouseTaskStatus.Assigned);
        }

        EnsureNoStockInHand();

        // Una planeada sin asignado no tiene qué quitar.
        if (AssignedMemberId is null)
        {
            throw new TaskTransitionException(Status.ToString(), "unassign");
        }

        AssignedMemberId = null;
        OfferExpiresAt = null;
        if (Status == WarehouseTaskStatus.Assigned)
        {
            Status = WarehouseTaskStatus.Ready;
        }

        Version++;
        Record(TaskEventKind.Unassigned, by, now);
    }

    public void ChangePriority(int priority, bool urgent, Guid by, DateTimeOffset now)
    {
        EnsureOpen("change-priority");
        EnsurePriority(priority);
        Priority = priority;
        Urgent = urgent;
        Version++;
        Record(TaskEventKind.PriorityChanged, by, now);
    }

    /// <summary>Pasa una tarea <c>Planned</c> o <c>Ready</c> a <see cref="WarehouseTaskStatus.Blocked"/>: sale del pool hasta que sus
    /// dependencias cierren (spec T5 §5.7). Una en curso o asignada no se bloquea.</summary>
    public void Block(TaskBlockedReason reason, Guid by, DateTimeOffset now)
    {
        EnsureStatus("block", WarehouseTaskStatus.Planned, WarehouseTaskStatus.Ready);
        EnterBlocked(reason, by, now);
        Version++;
    }

    /// <summary>Sus dependencias cerraron en <c>Done</c>: vuelve al pool (o a su asignado), con una antigüedad nueva
    /// (<see cref="ReleasedAt"/>) y un evento <see cref="TaskEventKind.Unblocked"/> del sistema.</summary>
    public void Unblock(DateTimeOffset now)
    {
        EnsureStatus("unblock", WarehouseTaskStatus.Blocked);
        BlockedReason = null;
        Release(Guid.Empty, now, TaskEventKind.Unblocked);
        Version++;
    }

    /// <summary>Una dependencia se canceló: no se libera lo que esperaba algo que no va a llegar. Se queda <c>Blocked</c> y lo deja dicho en
    /// la historia; el proceso dueño decide qué hacer con la tarea (spec T5 §5.7).</summary>
    public void NoteDependencyCancelled(DateTimeOffset now)
    {
        EnsureStatus("note-dependency-cancelled", WarehouseTaskStatus.Blocked);
        Version++;
        Record(TaskEventKind.Blocked, null, now, detail: "dependencia cancelada");
    }

    // Una tarea nace Blocked (sin versión nueva) o pasa a serlo; el evento lleva el motivo por nombre. Sin ReleasedAt: no está en el pool.
    private void EnterBlocked(TaskBlockedReason reason, Guid? by, DateTimeOffset now)
    {
        Status = WarehouseTaskStatus.Blocked;
        BlockedReason = reason;
        ReleasedAt = null;
        Record(TaskEventKind.Blocked, by, now, detail: reason.ToString());
    }

    /// <summary>Cancela la tarea y sus líneas abiertas. Es terminal. Con mercancía en la mano no se cancela: primero se recupera (T6 §5.3).
    /// Una tarea con algo hecho no queda <c>Cancelled</c> (DA-35, T6 §5.4): cierra <c>Done</c> con un <c>LineCancelled</c> y el motivo por
    /// cada línea abierta y <c>Completed</c>, sin el hecho <c>Cancelled</c> (V-6, aprobada por el owner el 2026-12-01). Una tarea
    /// <c>Cancelled</c> nunca movió stock.</summary>
    public void Cancel(string reason, Guid by, DateTimeOffset now)
    {
        EnsureOpen("cancel");
        // Spec T6 §6.2 y §6.4: con mercancía en la mano (una NeedsRecovery siempre la tiene) es 422 wms.task.stock_in_hand, antes que la
        // guarda de estado.
        EnsureNoStockInHand();
        // T6 §5.3: una NeedsRecovery se recupera (se reasigna) antes; no se cancela.
        if (Status == WarehouseTaskStatus.NeedsRecovery)
        {
            throw new TaskTransitionException(Status.ToString(), "cancel");
        }

        var detail = RequiredReason(reason);
        var open = _lines.Where(line => line.Status == TaskLineStatus.Open).ToList();
        foreach (var line in open)
        {
            line.Cancel(detail);
        }

        Version++;
        if (!_lines.Exists(line => line.Status is TaskLineStatus.Done or TaskLineStatus.Short))
        {
            MarkCancelled(detail, by, now, now);
            return;
        }

        foreach (var line in open)
        {
            Record(TaskEventKind.LineCancelled, by, now, lineId: line.Id, detail: detail);
        }

        MarkDone(by, now, now);
    }

    /// <summary>Si era la última línea abierta, la tarea se cierra. Una línea con mercancía en la mano no se cancela (T6 §5.3); las demás
    /// sí, y la que tenía algo hecho cierra <c>Short</c> (DA-35).</summary>
    public void CancelLine(Guid lineId, string reason, Guid by, DateTimeOffset now)
    {
        EnsureOpen("cancel-line");
        var line = LineOf(lineId);
        if (line.Status != TaskLineStatus.Open)
        {
            throw new TaskTransitionException(line.Status.ToString(), "cancel-line");
        }

        if (line.InHand > 0)
        {
            throw new TaskStockInHandException(line.InHand);
        }

        var detail = RequiredReason(reason);
        line.Cancel(detail);
        Version++;
        Record(TaskEventKind.LineCancelled, by, now, lineId: lineId, detail: detail);
        CloseIfFinished(by, now, now, detail);
    }

    /// <summary>Toma la tarea: cualquiera si está en el pool, sólo el asignado si está asignada. El lease es nuevo, salvo que la misma
    /// persona retome desde el mismo celular su reclamo vencido, que conserva el token para que las confirmaciones que dejó en cola
    /// sigan valiendo (DA-34).</summary>
    public void Claim(Guid memberId, string deviceId, DateTimeOffset now)
    {
        if (Status == WarehouseTaskStatus.Assigned && AssignedMemberId != memberId)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskAssignedToOther, "Esta tarea está asignada a otra persona.");
        }

        EnsureStatus("claim", WarehouseTaskStatus.Ready, WarehouseTaskStatus.Assigned, WarehouseTaskStatus.NeedsRecovery);
        // T6 §5.3 (D-6): una NeedsRecovery sólo la retoma quien la tenía; a otro se la pasa el supervisor con assign.
        if (Status == WarehouseTaskStatus.NeedsRecovery && ClaimedByMemberId != memberId)
        {
            throw new TaskTransitionException(Status.ToString(), "claim");
        }

        var device = RequiredDevice(deviceId);
        // Sólo un lease vencido deja un reclamo puesto en una tarea que se puede reclamar.
        var resumesOwnClaim = ClaimedByMemberId == memberId && ClaimedDeviceId == device && LeaseToken is not null;
        // Spec 2026-11-30 §5.4: reclamar una oferta automática es aceptarla.
        OfferExpiresAt = null;
        Status = WarehouseTaskStatus.InProgress;
        ClaimedByMemberId = memberId;
        ClaimedDeviceId = device;
        LeaseToken = resumesOwnClaim ? LeaseToken : Guid.NewGuid();
        Renew(now);
        Version++;
        Record(TaskEventKind.Claimed, memberId, now, deviceId: device);
    }

    public LeaseCheck CheckLease(Guid memberId, Guid leaseToken)
    {
        if (LeaseToken != leaseToken || ClaimedByMemberId != memberId)
        {
            return LeaseCheck.Lost;
        }

        return Status switch
        {
            WarehouseTaskStatus.InProgress => LeaseCheck.Valid,
            WarehouseTaskStatus.Ready => LeaseCheck.Resumable,
            WarehouseTaskStatus.Assigned when AssignedMemberId == memberId => LeaseCheck.Resumable,
            // T6 §5.3: la toma o la entrega tardía con su token reanuda la NeedsRecovery (el reclamo y el token ya coinciden).
            WarehouseTaskStatus.NeedsRecovery => LeaseCheck.Resumable,
            _ => LeaseCheck.Lost,
        };
    }

    /// <summary>Spec 2026-12-01 §4.3: el servidor corre el lease solo, sin latido de la app. El hub lo llama al conectar y al cerrar la
    /// última conexión del miembro (el plazo cuenta desde ahí), el barrido mientras sigue conectado y la pausa o el fin de turno (el plazo
    /// cuenta desde el cambio). Nunca acorta (una confirmación pudo dejarlo más lejos), no sube la versión ni deja hecho (como el latido:
    /// la pantalla del supervisor quedaría en 412) y no toca <see cref="LastActivityAt"/>: estar conectado no es actividad (D-5). Vale con
    /// el lease vencido mientras el barrido no haya pasado, como <see cref="RenewClaim"/>. Fuera de <c>InProgress</c> llega tarde y no es
    /// un error. Devuelve <c>true</c> si cambió algo.</summary>
    public bool ExtendLeaseTo(DateTimeOffset at)
    {
        var expiresAt = at + TaskTypePolicy.LeaseDuration(Type);
        if (Status != WarehouseTaskStatus.InProgress || LeaseExpiresAt >= expiresAt)
        {
            return false;
        }

        LeaseExpiresAt = expiresAt;
        return true;
    }

    /// <summary>Quien ya tiene la tarea en curso la vuelve a pedir («siguiente» o «reclamar»). Desde el mismo celular renueva el lease con
    /// el mismo token, sin evento ni versión, como el latido. Desde otro celular (dos celulares, opción A del owner, 2026-11-27) la tarea
    /// se mueve a ese celular: token nuevo, versión y un evento <c>Claimed</c> con el celular nuevo, y el primero queda con un token que
    /// ya no vale. Vale también con el lease vencido mientras el barrido no haya pasado: sigue en curso y nadie más pudo tomarla.</summary>
    public void RenewClaim(Guid memberId, string deviceId, DateTimeOffset now)
    {
        EnsureStatus("claim", WarehouseTaskStatus.InProgress);
        if (ClaimedByMemberId != memberId)
        {
            throw new InvalidOperationException($"Task {Id} is in progress for another member.");
        }

        var device = RequiredDevice(deviceId);
        if (ClaimedDeviceId == device)
        {
            Renew(now);
            return;
        }

        ClaimedDeviceId = device;
        LeaseToken = Guid.NewGuid();
        Renew(now);
        Version++;
        Record(TaskEventKind.Claimed, memberId, now, deviceId: device);
    }

    /// <summary>El operario devuelve la tarea al pool; deja de estar asignada si lo estaba a él. Conserva su antigüedad.</summary>
    public void Unclaim(Guid memberId, Guid leaseToken, TaskUnclaimReason reason, DateTimeOffset now)
    {
        EnsureValidLease(memberId, leaseToken);
        // T6 §5.3: con mercancía en la mano no se suelta; se entrega.
        EnsureNoStockInHand();
        var device = ClaimedDeviceId;
        Status = WarehouseTaskStatus.Ready;
        AssignedMemberId = null;
        ClearClaim();
        LastActivityAt = now;
        Version++;
        Record(TaskEventKind.Unclaimed, memberId, now, deviceId: device, detail: reason.ToString());
    }

    /// <summary>Devuelve la tarea al pool (o a su asignado) si el lease venció. Conserva quién la reclamó y su token: es lo que deja
    /// reanudar una confirmación tardía. Con mercancía en la mano (T6 §5.3) no vuelve al pool: pasa a <c>NeedsRecovery</c>, también si
    /// tenía asignado, con el hecho <c>NeedsRecovery</c> y sin <c>LeaseExpired</c>. Devuelve <c>true</c> si cambió algo.</summary>
    public bool ExpireLease(DateTimeOffset now)
    {
        if (Status != WarehouseTaskStatus.InProgress || LeaseExpiresAt is not { } expiresAt || expiresAt >= now)
        {
            return false;
        }

        var inHand = HasStockInHand;
        Status = inHand
            ? WarehouseTaskStatus.NeedsRecovery
            : AssignedMemberId is null ? WarehouseTaskStatus.Ready : WarehouseTaskStatus.Assigned;
        LeaseExpiresAt = null;
        Version++;
        Record(inHand ? TaskEventKind.NeedsRecovery : TaskEventKind.LeaseExpired, null, now);
        return true;
    }

    /// <summary>Confirma parte o todo de una línea. Con un lease reanudable, reanuda la tarea antes: la mercancía ya se movió en el
    /// piso. El llamador responde antes el lease perdido (<see cref="CheckLease"/>) y la línea inexistente
    /// (<see cref="FindLine"/>).</summary>
    /// <param name="occurredAt">Cuándo se escaneó, dentro de la ventana del ledger y no más de 5 minutos antes de la publicación de la tarea; sin él, <paramref name="now"/>. Es la fecha de
    /// los hechos que la confirmación deja en la historia y la de cierre (DA-36); el lease y la actividad usan
    /// <paramref name="now"/>.</param>
    /// <param name="memberIsBusy">La persona ya tiene otra tarea en curso: una confirmación tardía se anota sin reanudar ésta, que
    /// sigue donde está y sin lease (DA-32).</param>
    public WarehouseTaskLine ConfirmLine(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantity,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsureLineActionOfType(false, "confirm-line");
        // V-17: un tipo de dos pasos no confirma; toma y entrega.
        if (TaskTypePolicy.IsTwoStep(Type))
        {
            throw new TaskTransitionException(Status.ToString(), "confirm-line");
        }

        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId,
            leaseToken,
            deviceId,
            lineId,
            "confirm-line",
            now,
            occurredAt,
            line =>
            {
                if (quantity <= 0)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad confirmada tiene que ser mayor que cero.");
                }

                if (quantity > line.Remaining)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskQuantityExceedsRemaining, "La cantidad confirmada supera lo que falta de la línea.");
                }
            });

        // Después de validar: una confirmación rechazada no reanuda nada.
        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        line.Confirm(quantity);
        FinishLineWrite(staysReleased, now);
        Version++;
        Record(TaskEventKind.LineConfirmed, memberId, scannedAt, deviceId: device, lineId: lineId, quantity: quantity, recordedAt: now);
        CloseIfFinished(memberId, scannedAt, now);
        return line;
    }

    /// <summary>De lo que falta de la línea sólo había <paramref name="quantityFound"/> (puede ser cero). Lo encontrado se confirma
    /// como en <see cref="ConfirmLine"/>; la línea queda <c>Short</c> y la tarea se cierra si era la última abierta. Mismo lease,
    /// misma reanudación, misma regla de DA-32 y misma ventana y piso de <paramref name="occurredAt"/> que
    /// <see cref="ConfirmLine"/>. La diferencia no se ajusta en el piso: la propone el conteo (DA-18).</summary>
    public WarehouseTaskLine ShortLine(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantityFound,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsureLineActionOfType(false, "short-line");
        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId,
            leaseToken,
            deviceId,
            lineId,
            "short-line",
            now,
            occurredAt,
            line =>
            {
                if (quantityFound < 0)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad encontrada no puede ser negativa.");
                }

                if (quantityFound > line.Remaining)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskQuantityExceedsRemaining, "La cantidad encontrada supera lo que falta de la línea.");
                }

                // Encontrar todo no es un faltante: eso es confirmar.
                if (quantityFound == line.Remaining)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskLineInvalid,
                        "Si encontraste todo lo que falta, confirma la línea en vez de declarar un faltante.");
                }
            });

        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        // T6 §5.5.2: en dos pasos lo encontrado se toma (va a HANDLING), no se confirma en el destino.
        var twoStep = TaskTypePolicy.IsTwoStep(Type);
        if (quantityFound > 0)
        {
            if (twoStep)
            {
                line.Take(quantityFound);
            }
            else
            {
                line.Confirm(quantityFound);
            }
        }

        FinishLineWrite(staysReleased, now);
        Version++;
        if (quantityFound > 0)
        {
            Record(
                twoStep ? TaskEventKind.LineTaken : TaskEventKind.LineConfirmed,
                memberId,
                scannedAt,
                deviceId: device,
                lineId: lineId,
                quantity: quantityFound,
                recordedAt: now);
        }

        var missing = line.Remaining;
        line.MarkShort();
        Record(TaskEventKind.LineShort, memberId, scannedAt, deviceId: device, lineId: lineId, quantity: missing, recordedAt: now);
        KeepStockInHandWithItsClaimant(staysReleased, now);
        CloseIfFinished(memberId, scannedAt, now);
        return line;
    }

    /// <summary>Spec T7 §5.4 pasos 1 y 4: el empacador abrió o cerró una placa. No toca líneas ni stock: deja el hecho
    /// (<see cref="TaskEventKind.HandlingUnitOpened"/> o <see cref="TaskEventKind.HandlingUnitClosed"/>, con la placa en <c>detail</c>) y,
    /// como toda acción del operario, reanuda con un lease reanudable salvo DA-32. El llamador responde antes el lease perdido.</summary>
    public void RecordBoxAction(
        TaskEventKind kind,
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid handlingUnitId,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsurePack("box-action");
        if (kind is not (TaskEventKind.HandlingUnitOpened or TaskEventKind.HandlingUnitClosed))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A box action opens or closes a handling unit.");
        }

        EnsureOpen("box-action");
        var lease = CheckLease(memberId, leaseToken);
        if (lease == LeaseCheck.Lost)
        {
            throw new InvalidOperationException($"Task {Id} cannot act with a lost lease.");
        }

        var device = RequiredDevice(deviceId);
        var scannedAt = ScannedAt(now, occurredAt);
        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        FinishLineWrite(staysReleased, now);
        Version++;
        Record(kind, memberId, scannedAt, deviceId: device, detail: handlingUnitId.ToString(), recordedAt: now);
    }

    /// <summary>Spec T7 §5.4 paso 2: el empacador mete <paramref name="quantity"/> de la línea en una placa. Un paso: <c>confirmed += q</c>, la
    /// línea queda <c>Done</c> al llegar a lo planeado, pero la tarea no cierra (cierra con <c>finish</c>). Hecho <c>LineConfirmed</c> con
    /// <c>detail = "pack:{placa}"</c>. Mismo lease, reanudación, DA-32, ventana y piso que <see cref="ConfirmLine"/>.</summary>
    public WarehouseTaskLine PackLine(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantity,
        Guid handlingUnitId,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsurePack("pack-line");
        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId,
            leaseToken,
            deviceId,
            lineId,
            "pack-line",
            now,
            occurredAt,
            line =>
            {
                if (quantity <= 0)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad empacada tiene que ser mayor que cero.");
                }

                if (quantity > line.Remaining)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskQuantityExceedsRemaining, "La cantidad empacada supera lo que falta de la línea.");
                }
            });

        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        line.Confirm(quantity);
        FinishLineWrite(staysReleased, now);
        Version++;
        Record(
            TaskEventKind.LineConfirmed,
            memberId,
            scannedAt,
            deviceId: device,
            lineId: lineId,
            quantity: quantity,
            detail: $"pack:{handlingUnitId}",
            recordedAt: now);
        return line;
    }

    /// <summary>Spec T7 §5.4 paso 3: el empacador saca de una placa <c>Building</c> lo que esa línea había metido (el error de dedo antes de
    /// cerrarla). <c>confirmed −= q</c> y la línea vuelve a <c>Open</c>; hecho <see cref="TaskEventKind.LineUnpacked"/> con la placa en
    /// <c>detail</c>. Vale sobre una línea <c>Open</c> o <c>Done</c>; cuánto metió esa línea en esa placa lo valida quien llama, que ve el
    /// ledger.</summary>
    public WarehouseTaskLine UnpackLine(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantity,
        Guid handlingUnitId,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsurePack("unpack-line");
        EnsureOpen("unpack-line");
        var lease = CheckLease(memberId, leaseToken);
        if (lease == LeaseCheck.Lost)
        {
            throw new InvalidOperationException($"Task {Id} cannot act on a line with a lost lease.");
        }

        var device = RequiredDevice(deviceId);
        var line = LineOf(lineId);
        if (line.Status is not (TaskLineStatus.Open or TaskLineStatus.Done))
        {
            throw new TaskTransitionException(line.Status.ToString(), "unpack-line");
        }

        if (quantity <= 0)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad que se saca tiene que ser mayor que cero.");
        }

        if (quantity > line.QuantityConfirmed)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskQuantityExceedsRemaining, "No puedes sacar más de lo que esta línea metió en la placa.");
        }

        var scannedAt = ScannedAt(now, occurredAt);
        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        line.Unconfirm(quantity);
        FinishLineWrite(staysReleased, now);
        Version++;
        Record(
            TaskEventKind.LineUnpacked,
            memberId,
            scannedAt,
            deviceId: device,
            lineId: lineId,
            quantity: quantity,
            detail: handlingUnitId.ToString(),
            recordedAt: now);
        return line;
    }

    /// <summary>Spec T7 §5.4 «Cierre del <c>Pack</c>»: el empacador termina. Exige todas las líneas cerradas (<c>Done</c> o <c>Short</c>); lo demás
    /// (nada suelto, ninguna placa abierta con saldo, ninguna novedad que bloquee, el pedido sin cambios) lo comprueba quien llama, que ve el
    /// ledger y Quotations. Cierra <c>Done</c>. Mismo lease, reanudación, DA-32, ventana y piso que <see cref="ConfirmLine"/>.</summary>
    public void FinishPack(
        Guid memberId, Guid leaseToken, string deviceId, DateTimeOffset now, DateTimeOffset? occurredAt = null, bool memberIsBusy = false)
    {
        EnsurePack("finish");
        EnsureOpen("finish");
        var lease = CheckLease(memberId, leaseToken);
        if (lease == LeaseCheck.Lost)
        {
            throw new InvalidOperationException($"Task {Id} cannot finish with a lost lease.");
        }

        if (_lines.Exists(line => line.Status == TaskLineStatus.Open))
        {
            throw new TaskTransitionException(Status.ToString(), "finish");
        }

        var device = RequiredDevice(deviceId);
        var scannedAt = ScannedAt(now, occurredAt);
        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        FinishLineWrite(staysReleased, now);
        Version++;
        MarkDone(memberId, scannedAt, now);
    }

    /// <summary>Spec T7 §5.4 paso 5 (plan V-5): en un empaque, <paramref name="quantityFound"/> es lo que <b>sí está</b> de la línea (lo ya empacado
    /// más lo que hay por empacar en la estación): entre lo confirmado y lo planeado, sin llegar a lo planeado. No confirma nada (confirmar es meter
    /// en placa); la línea queda <c>Short</c> con un <c>LineShort</c> por lo que falta (<c>planeado − encontrado</c>), que se devuelve. Lo encontrado
    /// sin empacar sigue asignado en la estación y lo recoge otra línea del mismo <c>Pack</c>. Mismo lease, reanudación, DA-32, ventana y piso que
    /// <see cref="ConfirmLine"/>.</summary>
    public decimal ShortPackLine(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantityFound,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsurePack("short-line");
        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId,
            leaseToken,
            deviceId,
            lineId,
            "short-line",
            now,
            occurredAt,
            line =>
            {
                if (quantityFound < line.QuantityConfirmed)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskLineInvalid, "Lo encontrado no puede ser menos de lo que ya empacaste de la línea.");
                }

                if (quantityFound >= line.QuantityPlanned)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskLineInvalid, "Si está todo lo de la línea, empácalo en vez de declarar un faltante.");
                }
            });

        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        FinishLineWrite(staysReleased, now);
        Version++;
        var missing = line.QuantityPlanned - quantityFound;
        line.MarkShort();
        Record(TaskEventKind.LineShort, memberId, scannedAt, deviceId: device, lineId: lineId, quantity: missing, recordedAt: now);
        return missing;
    }

    /// <summary>Spec T7 §5.10: el empacador escaneó otro producto donde la línea espera el suyo. La línea no cambia de planeado (lo que tenía en la
    /// estación vuelve al bin del pick y lo trae la <c>Exchange</c>); sólo valida la línea abierta y la cantidad (<c>0 &lt; q ≤</c> lo que falta) y, como
    /// toda acción del operario, reanuda con un lease reanudable salvo DA-32 y sube la versión. No deja un hecho propio: la novedad es el registro
    /// (un <see cref="TaskEventKind"/> nuevo sería un riesgo de despliegue).</summary>
    public WarehouseTaskLine ReportWrongItem(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantity,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsurePack("wrong-item");
        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId,
            leaseToken,
            deviceId,
            lineId,
            "wrong-item",
            now,
            occurredAt,
            line =>
            {
                if (quantity <= 0)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad tiene que ser mayor que cero.");
                }

                if (quantity > line.Remaining)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskQuantityExceedsRemaining, "La cantidad supera lo que falta por empacar de la línea.");
                }
            });

        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        FinishLineWrite(staysReleased, now);
        Version++;
        return line;
    }

    private void EnsurePack(string action)
    {
        if (Type != WarehouseTaskType.Pack)
        {
            throw new TaskTransitionException(Status.ToString(), action);
        }
    }

    /// <summary>Spec T6 §5.5.1: el operario toma parte o todo de una línea de un tipo de dos pasos: sale del bin hacia <c>HANDLING</c>. La
    /// línea queda <c>Done</c> si se tomó todo lo planeado, pero la tarea no cierra: lo tomado sigue en la mano hasta entregar. El lote
    /// escaneado tiene que ser el de la línea si ella lo fija. Mismo lease, misma reanudación, misma regla de DA-32 y misma ventana y piso de
    /// <paramref name="occurredAt"/> que <see cref="ConfirmLine"/>.</summary>
    public WarehouseTaskLine TakeLine(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantity,
        LotId? lotId,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsureTwoStep("take-line");
        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId,
            leaseToken,
            deviceId,
            lineId,
            "take-line",
            now,
            occurredAt,
            line =>
            {
                if (quantity <= 0)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad tomada tiene que ser mayor que cero.");
                }

                if (quantity > line.Remaining)
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskQuantityExceedsRemaining, "La cantidad tomada supera lo que falta de la línea.");
                }

                if (line.LotId is { } fixedLot && lotId is { } scanned && scanned != fixedLot)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
                }
            });

        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        line.Take(quantity);
        FinishLineWrite(staysReleased, now);
        Version++;
        Record(TaskEventKind.LineTaken, memberId, scannedAt, deviceId: device, lineId: lineId, quantity: quantity, recordedAt: now);
        KeepStockInHandWithItsClaimant(staysReleased, now);
        return line;
    }

    /// <summary>Spec T6 §5.5.3: el operario entrega todo lo que tiene en la mano. Por cada línea con mercancía en <c>HANDLING</c> un
    /// <c>LineConfirmed</c> con la cantidad y <c>detail = "deliver"</c>; después la tarea cierra si ya no queda nada por tomar ni en la
    /// mano. Sin nada en la mano es 422 <c>wms.task.nothing_in_hand</c>. Mismo lease, misma reanudación, misma regla de DA-32 y misma
    /// ventana y piso de <paramref name="occurredAt"/> que <see cref="ConfirmLine"/>. El llamador responde antes el lease perdido.</summary>
    public IReadOnlyList<DeliveredLine> Deliver(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsureTwoStep("deliver");
        var lease = CheckLease(memberId, leaseToken);
        if (lease == LeaseCheck.Lost)
        {
            throw new InvalidOperationException($"Task {Id} cannot deliver with a lost lease.");
        }

        var device = RequiredDevice(deviceId);
        if (!HasStockInHand)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskNothingInHand, "No tienes nada en la mano para entregar.");
        }

        var scannedAt = ScannedAt(now, occurredAt);
        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        var delivered = new List<DeliveredLine>();
        foreach (var line in _lines.Where(line => line.InHand > 0))
        {
            delivered.Add(new DeliveredLine(line.Id, line.Deliver()));
        }

        FinishLineWrite(staysReleased, now);
        Version++;
        foreach (var item in delivered)
        {
            Record(
                TaskEventKind.LineConfirmed,
                memberId,
                scannedAt,
                deviceId: device,
                lineId: item.LineId,
                quantity: item.Quantity,
                detail: "deliver",
                recordedAt: now);
        }

        CloseIfFinished(memberId, scannedAt, now);
        LeaveNeedsRecoveryWithAnEmptyHand(now);
        return delivered;
    }

    /// <summary>Revisión final (G2): <c>NeedsRecovery</c> sólo con mercancía en la mano. Entregar es lo único que vacía la mano (cancelar la
    /// línea o la tarea con mercancía es 422, y un faltante sin nada encontrado no la toca); si la entrega fue tardía de quien está ocupado
    /// en otra (DA-32), la tarea seguiría <c>NeedsRecovery</c> sin nada que recuperar: el supervisor no podría cancelarla ni el tablero la
    /// mostraría. Vuelve al pool o a su asignado como <see cref="ExpireLease"/> sin stock: conserva reclamo y token, con el hecho
    /// <c>LeaseExpired</c> del sistema.</summary>
    private void LeaveNeedsRecoveryWithAnEmptyHand(DateTimeOffset now)
    {
        if (Status != WarehouseTaskStatus.NeedsRecovery || HasStockInHand)
        {
            return;
        }

        Status = AssignedMemberId is null ? WarehouseTaskStatus.Ready : WarehouseTaskStatus.Assigned;
        LeaseExpiresAt = null;
        Record(TaskEventKind.LeaseExpired, null, now);
    }

    /// <summary>Spec T6 §5.9: deja de tomar (el pedido se canceló). Cada línea abierta cierra con un <c>LineCancelled</c> y el motivo:
    /// <c>Short</c> si se tomó algo, <c>Cancelled</c> si no (DA-35). La tarea sigue en su estado mientras tenga mercancía en la mano (hay
    /// que entregarla); sin ella, cierra como cualquier otra.</summary>
    public void StopTaking(string reason, DateTimeOffset now)
    {
        EnsureTwoStep("stop-taking");
        EnsureOpen("stop-taking");
        var detail = RequiredReason(reason);
        var open = _lines.Where(line => line.Status == TaskLineStatus.Open).ToList();
        if (open.Count == 0)
        {
            return;
        }

        foreach (var line in open)
        {
            line.Cancel(detail);
        }

        Version++;
        foreach (var line in open)
        {
            Record(TaskEventKind.LineCancelled, null, now, lineId: line.Id, detail: detail);
        }

        CloseIfFinished(Guid.Empty, now, now, detail);
    }

    /// <summary>Revisión del Bloque 2 (T6 §5.3): con mercancía en la mano una tarea sólo está <c>InProgress</c>, <c>NeedsRecovery</c> o
    /// <c>Assigned</c> tras reasignarla. Una toma (o un faltante con algo encontrado) tardía de quien la tuvo, mientras está ocupado en otra
    /// (DA-32), no la reanuda: si la tarea estaba en el pool o asignada, quedaría ahí con stock en la mano y el motor, «siguiente» o el barrido
    /// la tratarían como libre. Pasa a <c>NeedsRecovery</c> a nombre del mismo reclamante (conserva reclamo y token), como si su lease hubiera
    /// vencido con la mercancía.</summary>
    private void KeepStockInHandWithItsClaimant(bool staysReleased, DateTimeOffset now)
    {
        if (!staysReleased || !HasStockInHand || Status is not (WarehouseTaskStatus.Ready or WarehouseTaskStatus.Assigned))
        {
            return;
        }

        Status = WarehouseTaskStatus.NeedsRecovery;
        LeaseExpiresAt = null;
        OfferExpiresAt = null;
        Record(TaskEventKind.NeedsRecovery, null, now);
    }

    private void EnsureTwoStep(string action)
    {
        if (!TaskTypePolicy.IsTwoStep(Type))
        {
            throw new TaskTransitionException(Status.ToString(), action);
        }
    }

    /// <summary>El operario reporta que un bin sugerido está lleno (spec T4 §5.5): sólo en un almacenamiento dirigido y sobre una línea
    /// abierta. No mueve nada ni cierra la línea; la tarea sube de versión (la pantalla del supervisor ve que cambió) y renueva el
    /// lease. No deja evento propio: un <see cref="TaskEventKind"/> nuevo sería un riesgo de despliegue (spec T4 §5.9). Mismo lease,
    /// misma reanudación, misma regla de DA-32 y misma ventana y piso de <paramref name="occurredAt"/> que <see cref="ConfirmLine"/>.
    /// Las sugerencias nuevas las guarda quien llama (<see cref="SuggestDestinations"/>).</summary>
    public WarehouseTaskLine ReportLocationFull(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        if (Type != WarehouseTaskType.Putaway)
        {
            throw new TaskTransitionException(Status.ToString(), "location-full");
        }

        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId, leaseToken, deviceId, lineId, "location-full", now, occurredAt, _ => { });
        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        FinishLineWrite(staysReleased, now);
        Version++;
        return line;
    }

    /// <summary>El operario cuenta lo que hay en la ubicación de la línea, a ciegas (DA-40): <paramref name="quantityCounted"/> puede
    /// ser cero. El lote escaneado completa una línea que no fijaba lote; uno distinto del fijado es 422. Mismo lease, misma
    /// reanudación, misma regla de DA-32 y misma ventana y piso de <paramref name="occurredAt"/> que <see cref="ConfirmLine"/>. No
    /// toca stock: la diferencia con lo esperado la calcula el servidor al cerrarse el conteo.</summary>
    public WarehouseTaskLine RecordCount(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        decimal quantityCounted,
        LotId? lotId,
        DateTimeOffset now,
        DateTimeOffset? occurredAt = null,
        bool memberIsBusy = false)
    {
        EnsureLineActionOfType(true, "count-line");
        var (line, lease, device, scannedAt) = PrepareLineWrite(
            memberId,
            leaseToken,
            deviceId,
            lineId,
            "count-line",
            now,
            occurredAt,
            line =>
            {
                if (quantityCounted < 0)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad contada no puede ser negativa.");
                }

                if (line.LotId is { } fixedLot && lotId is { } scanned && scanned != fixedLot)
                {
                    throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
                }
            });

        var staysReleased = ApplyLease(lease, memberIsBusy, memberId, device, scannedAt, now);
        line.RecordCount(quantityCounted, lotId);
        FinishLineWrite(staysReleased, now);
        Version++;
        Record(
            TaskEventKind.LineConfirmed,
            memberId,
            scannedAt,
            deviceId: device,
            lineId: lineId,
            quantity: quantityCounted,
            detail: "count",
            recordedAt: now);
        CloseIfFinished(memberId, scannedAt, now);
        return line;
    }

    // Las líneas de un Count se cierran contando y las de un movimiento confirmando: la otra acción es una transición inválida.
    private void EnsureLineActionOfType(bool byCount, string action)
    {
        if (TaskTypePolicy.ConfirmsByCount(Type) != byCount)
        {
            throw new TaskTransitionException(Status.ToString(), action);
        }
    }

    /// <summary>Lo que comparten las acciones del operario sobre una línea: lease perdido (el llamador ya lo respondió), celular,
    /// línea abierta, la validación de cantidades propia de la acción, la ventana del ledger y el piso de la publicación. No cambia
    /// nada.</summary>
    private (WarehouseTaskLine Line, LeaseCheck Lease, string Device, DateTimeOffset ScannedAt) PrepareLineWrite(
        Guid memberId,
        Guid leaseToken,
        string deviceId,
        Guid lineId,
        string action,
        DateTimeOffset now,
        DateTimeOffset? occurredAt,
        Action<WarehouseTaskLine> validateQuantity)
    {
        var lease = CheckLease(memberId, leaseToken);
        if (lease == LeaseCheck.Lost)
        {
            throw new InvalidOperationException($"Task {Id} cannot act on a line with a lost lease.");
        }

        var device = RequiredDevice(deviceId);
        var line = LineOf(lineId);
        if (line.Status != TaskLineStatus.Open)
        {
            throw new TaskTransitionException(line.Status.ToString(), action);
        }

        validateQuantity(line);
        return (line, lease, device, ScannedAt(now, occurredAt));
    }

    /// <summary>La hora del escaneo de una acción del operario: dentro de la ventana del ledger y no muy anterior a la publicación.</summary>
    private DateTimeOffset ScannedAt(DateTimeOffset now, DateTimeOffset? occurredAt)
    {
        // timestamptz sólo admite offset cero.
        var scannedAt = (occurredAt ?? now).ToUniversalTime();
        LedgerEntryRules.EnsureOccurredAtInWindow(scannedAt, now);

        // B2: un escaneo muy anterior a la publicación es imposible (sin publicar, a la creación); la holgura es la del reloj del
        // ledger, para que un celular atrasado no se quede con un 422 permanente. Mismo código que la ventana del ledger.
        if (scannedAt < (ReleasedAt ?? CreatedAt).AddMinutes(-LedgerEntryRules.ClockToleranceMinutes))
        {
            throw new WmsDomainException(
                WmsErrorCodes.MovementOccurredAtOutOfRange,
                "La fecha del escaneo no puede ser anterior a la publicación de la tarea por más de 5 minutos.");
        }

        return scannedAt;
    }

    /// <summary>Con un lease reanudable y una persona libre, la tarea vuelve a <c>InProgress</c>. Devuelve <c>true</c> si se queda
    /// donde estaba (DA-32).</summary>
    private bool ApplyLease(
        LeaseCheck lease, bool memberIsBusy, Guid memberId, string device, DateTimeOffset scannedAt, DateTimeOffset now)
    {
        var staysReleased = lease == LeaseCheck.Resumable && memberIsBusy;
        if (lease == LeaseCheck.Resumable && !memberIsBusy)
        {
            Status = WarehouseTaskStatus.InProgress;
            Record(TaskEventKind.LeaseResumed, memberId, scannedAt, deviceId: device, recordedAt: now);
        }

        return staysReleased;
    }

    private void FinishLineWrite(bool staysReleased, DateTimeOffset now)
    {
        if (staysReleased)
        {
            LastActivityAt = now;
        }
        else
        {
            Renew(now);
        }
    }

    // Guid.Empty es el sistema (un Count generado por una novedad): su hecho no lleva persona.
    private void Release(Guid by, DateTimeOffset now, TaskEventKind kind = TaskEventKind.Published)
    {
        Status = AssignedMemberId is null ? WarehouseTaskStatus.Ready : WarehouseTaskStatus.Assigned;
        ReleasedAt = now;
        Record(kind, by == Guid.Empty ? null : by, now);
    }

    /// <summary>Sin líneas abiertas y sin mercancía en la mano (T6 §5.3) la tarea se cierra: <c>Done</c> si alguna quedó <c>Done</c> o
    /// <c>Short</c>, <c>Cancelled</c> si se cancelaron todas. <paramref name="cancelReason"/> sólo falta al confirmar, entregar o declarar
    /// un faltante, donde siempre queda al menos una <c>Done</c> o <c>Short</c> si no hay abiertas.
    /// </summary>
    private void CloseIfFinished(Guid by, DateTimeOffset now, DateTimeOffset recordedAt, string? cancelReason = null)
    {
        if (_lines.Exists(line => line.Status == TaskLineStatus.Open) || HasStockInHand)
        {
            return;
        }

        // Spec T7 §5.4 (plan V-2): un Pack no cierra al empacar la última unidad; cierra con finish, que compara el pedido con Quotations. La
        // excepción es la cancelación de su última línea abierta sin nada empacado (revisión T7a #4): cierra Cancelled. Con algo empacado sigue
        // abierto: lo que está en placas espera a finish.
        if (Type == WarehouseTaskType.Pack
            && (cancelReason is null || _lines.Exists(line => line.Status is TaskLineStatus.Done or TaskLineStatus.Short)))
        {
            return;
        }

        if (_lines.Exists(line => line.Status is TaskLineStatus.Done or TaskLineStatus.Short))
        {
            MarkDone(by, now, recordedAt);
            return;
        }

        MarkCancelled(cancelReason ?? throw new InvalidOperationException($"Task {Id} has no confirmed line."), by, now, recordedAt);
    }

    private void MarkDone(Guid by, DateTimeOffset now, DateTimeOffset recordedAt)
    {
        OfferExpiresAt = null;
        Status = WarehouseTaskStatus.Done;
        BlockedReason = null;
        CompletedAt = now;
        ClearClaim();
        Record(TaskEventKind.Completed, by, now, recordedAt: recordedAt);
    }

    /// <summary>T6 §5.3: soltar, retener, desasignar o cancelar con mercancía en la mano es 422 <c>wms.task.stock_in_hand</c>.</summary>
    private void EnsureNoStockInHand()
    {
        if (HasStockInHand)
        {
            throw new TaskStockInHandException(QuantityInHand);
        }
    }

    private void MarkCancelled(string reason, Guid by, DateTimeOffset now, DateTimeOffset recordedAt)
    {
        OfferExpiresAt = null;
        Status = WarehouseTaskStatus.Cancelled;
        BlockedReason = null;
        CancelledAt = now;
        CancelReason = reason;
        ClearClaim();
        Record(TaskEventKind.Cancelled, by, now, detail: reason, recordedAt: recordedAt);
    }

    /// <summary>Extiende el lease desde <paramref name="now"/> y marca la actividad.</summary>
    private void Renew(DateTimeOffset now)
    {
        LeaseExpiresAt = now + TaskTypePolicy.LeaseDuration(Type);
        LastActivityAt = now;
    }

    private void ClearClaim()
    {
        ClaimedByMemberId = null;
        ClaimedDeviceId = null;
        LeaseToken = null;
        LeaseExpiresAt = null;
    }

    private void EnsureValidLease(Guid memberId, Guid leaseToken)
    {
        if (CheckLease(memberId, leaseToken) != LeaseCheck.Valid)
        {
            throw new InvalidOperationException($"Task {Id} has no valid lease for this member and token.");
        }
    }

    private static string RequiredDevice(string deviceId)
    {
        var trimmed = (deviceId ?? string.Empty).Trim();
        return trimmed.Length is 0 or > DeviceIdMaxLength
            ? throw new ArgumentException($"The device id has between 1 and {DeviceIdMaxLength} characters.", nameof(deviceId))
            : trimmed;
    }

    /// <summary>El llamador comprueba antes con <see cref="FindLine"/> y responde 404: llegar acá con otra línea es un error de
    /// cableado.</summary>
    private WarehouseTaskLine LineOf(Guid lineId) =>
        FindLine(lineId) ?? throw new InvalidOperationException($"Line {lineId} does not belong to task {Id}.");

    private void EnsureStatus(string action, params ReadOnlySpan<WarehouseTaskStatus> allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new TaskTransitionException(Status.ToString(), action);
        }
    }

    /// <summary>Cualquier estado que no sea terminal (una <c>Blocked</c> también está abierta: se cancela y cambia de prioridad; una
    /// <c>NeedsRecovery</c>, T6, se reasigna, cambia de prioridad o cancela una línea).</summary>
    private void EnsureOpen(string action) =>
        EnsureStatus(
            action,
            WarehouseTaskStatus.Planned,
            WarehouseTaskStatus.Ready,
            WarehouseTaskStatus.Assigned,
            WarehouseTaskStatus.InProgress,
            WarehouseTaskStatus.Blocked,
            WarehouseTaskStatus.NeedsRecovery);

    private static void EnsurePriority(int priority)
    {
        if (priority is < MinPriority or > MaxPriority)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, $"La prioridad de una tarea va de {MinPriority} a {MaxPriority}.");
        }
    }

    private static string RequiredReason(string? reason) =>
        OptionalReason(reason)
        ?? throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "Escribe el motivo.");

    private static string? OptionalReason(string? reason)
    {
        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        return trimmed?.Length > ReasonMaxLength
            ? throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, $"El motivo tiene a lo sumo {ReasonMaxLength} caracteres.")
            : trimmed;
    }

    private void Record(
        TaskEventKind kind,
        Guid? memberId,
        DateTimeOffset at,
        string? deviceId = null,
        Guid? lineId = null,
        decimal? quantity = null,
        string? detail = null,
        DateTimeOffset? recordedAt = null) =>
        _events.Add(
            WarehouseTaskEvent.Record(
                TenantId, Id, kind, memberId == Guid.Empty ? null : memberId, deviceId, lineId, quantity, detail, at, recordedAt ?? at));
}

/// <summary>Lo que una entrega sacó de <c>HANDLING</c> por línea (spec T6 §5.5.3): el handler arma con esto las entradas del ledger.</summary>
public sealed record DeliveredLine(Guid LineId, decimal Quantity);
