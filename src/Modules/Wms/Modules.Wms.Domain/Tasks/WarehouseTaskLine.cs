using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Domain.Tasks;

/// <summary>Una línea de tarea: cuánto de una variante hay que llevar de una ubicación a otra. Las cantidades van en unidad base.
/// Sólo la cambia su tarea.</summary>
public sealed class WarehouseTaskLine
{
    private WarehouseTaskLine()
    {
    }

    public Guid Id { get; private set; }

    /// <summary><c>null</c> sólo en la línea de un <c>Stage</c> (spec T7 §5.7), que mueve una placa entera (<see cref="HandlingUnitId"/>):
    /// <c>CK_task_lines_subject</c> exige una de las dos. Toda línea que mueve una variante la tiene.</summary>
    public Guid? VariantId { get; private set; }

    /// <summary>Spec T7 §5.7: la placa que mueve la línea de un <c>Stage</c>; <c>null</c> en las demás.</summary>
    public Guid? HandlingUnitId { get; private set; }

    /// <summary><c>null</c>: la línea no fija lote.</summary>
    public LotId? LotId { get; private set; }

    public StockStatus StockStatus { get; private set; }

    public LocationId FromLocationId { get; private set; }

    /// <summary><c>null</c>: el operario elige destino, sólo en los tipos que lo admiten.</summary>
    public LocationId? ToLocationId { get; private set; }

    public decimal QuantityPlanned { get; private set; }

    public decimal QuantityConfirmed { get; private set; }

    /// <summary>Spec T6 §5.3: en un tipo de dos pasos, lo que salió del bin hacia <c>HANDLING</c> (<see cref="QuantityConfirmed"/> es lo que
    /// salió de <c>HANDLING</c> hacia el destino). Cero siempre en uno de un paso.</summary>
    public decimal QuantityTaken { get; private set; }

    /// <summary>Lo que el operario contó, sólo en la línea de un <c>Count</c>; <c>null</c> mientras no cuenta. Cero es una cuenta
    /// válida.</summary>
    public decimal? QuantityCounted { get; private set; }

    /// <summary>T5 D-11: la asignación (<see cref="Reservation"/> con ubicación) que esta línea mueve; la fila viaja con el stock cuando
    /// la línea se confirma. <c>null</c> en toda línea que no es de un reabastecimiento.</summary>
    public Guid? ReservationId { get; private set; }

    // null: nunca se calcularon (lo de cualquier tipo salvo Putaway). El campo se mapea a uuid[] sin FK: un id viejo falla la validación
    // de destino al confirmar, no el guardado.
    private List<Guid>? _suggestedLocationIds;

    /// <summary>Las ubicaciones que el servidor sugirió al reclamar una tarea <c>Putaway</c> (hasta
    /// <see cref="PutawayRanker.MaxSuggestions"/>), la primera igual a <see cref="ToLocationId"/>. Vacía fuera de <c>Putaway</c> o sin
    /// candidatas. Escanear una de ellas no pide motivo; cualquier otra sí.</summary>
    public IReadOnlyList<LocationId> SuggestedLocationIds =>
        _suggestedLocationIds is null ? [] : [.. _suggestedLocationIds.Select(id => new LocationId(id))];

    public TaskLineStatus Status { get; private set; }

    public string? CancelReason { get; private set; }

    public int Position { get; private set; }

    /// <summary>Lo que falta de la línea: en un paso, lo que falta confirmar; en dos (spec T6 §5.3), lo que falta tomar del bin. En un
    /// paso <see cref="QuantityTaken"/> es cero, así que la fórmula es la de siempre.</summary>
    public decimal Remaining => QuantityPlanned - Math.Max(QuantityTaken, QuantityConfirmed);

    /// <summary>Spec T6 §5.3: lo que esta línea tiene en <c>HANDLING</c> (tomado y no entregado). Cero en un tipo de un paso.</summary>
    public decimal InHand => Math.Max(0, QuantityTaken - QuantityConfirmed);

    public static WarehouseTaskLine Create(
        Guid variantId, LotId? lotId, StockStatus stockStatus, LocationId from, LocationId? to, decimal quantity, Guid? reservationId = null)
    {
        if (quantity <= 0)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad de una línea de tarea tiene que ser mayor que cero.");
        }

        if (to == from)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLocationInvalid, "El origen y el destino de una línea no pueden ser el mismo.");
        }

        return new WarehouseTaskLine
        {
            Id = Guid.CreateVersion7(),
            VariantId = variantId,
            LotId = lotId,
            StockStatus = stockStatus,
            FromLocationId = from,
            ToLocationId = to,
            QuantityPlanned = quantity,
            ReservationId = reservationId,
            Status = TaskLineStatus.Open,
        };
    }

    /// <summary>La línea de un conteo: una clave sin destino y con lo planeado en cero. Lo esperado no vive en la línea: el servidor lo
    /// calcula al contar, y así nada que llegue al operario lo revela (DA-39).</summary>
    public static WarehouseTaskLine CreateCount(Guid variantId, LotId? lotId, StockStatus stockStatus, LocationId location) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            VariantId = variantId,
            LotId = lotId,
            StockStatus = stockStatus,
            FromLocationId = location,
            ToLocationId = null,
            QuantityPlanned = 0,
            Status = TaskLineStatus.Open,
        };

    /// <summary>La línea de un almacenamiento dirigido: lo recibido en el muelle (<c>Received</c>), sin destino. El destino lo sugiere el
    /// servidor al reclamar la tarea (<see cref="WarehouseTask.SuggestDestinations"/>).</summary>
    public static WarehouseTaskLine CreatePutaway(Guid variantId, LotId? lotId, LocationId dock, decimal quantity) =>
        Create(variantId, lotId, StockStatus.Received, dock, null, quantity);

    /// <summary>La línea de un <c>Putaway</c> de devolución (spec T7 §5.11, D-22): un saldo <c>Available</c> del pedido en una estación o un carril, sin
    /// destino (lo sugiere el servidor al reclamar) y, si estaba en una placa, con la placa de origen: confirmar mueve <c>(origen, placa) → (bin,
    /// suelto)</c>.</summary>
    public static WarehouseTaskLine CreateReturn(Guid variantId, LotId? lotId, LocationId from, decimal quantity, Guid? handlingUnitId)
    {
        var line = Create(variantId, lotId, StockStatus.Available, from, null, quantity);
        line.HandlingUnitId = handlingUnitId;
        return line;
    }

    /// <summary>La línea de un picking (spec T6 §5.6): de un bin de picking, sin destino (se escoge al entregar), <c>Available</c>, con
    /// el lote y la asignación que viaja con la mercancía.</summary>
    public static WarehouseTaskLine CreatePick(Guid variantId, LotId? lotId, LocationId from, decimal quantity, Guid? reservationId) =>
        Create(variantId, lotId, StockStatus.Available, from, null, quantity, reservationId);

    /// <summary>La línea de un cruce (spec T8 §5.4): del muelle, sin destino (la estación se escoge al confirmar), <c>Available</c>, con el lote y la
    /// asignación que viaja con la mercancía.</summary>
    public static WarehouseTaskLine CreateCrossDock(Guid variantId, LotId? lotId, LocationId dock, decimal quantity, Guid reservationId) =>
        Create(variantId, lotId, StockStatus.Available, dock, null, quantity, reservationId);

    /// <summary>La línea de un empaque (spec T7 §5.4, plan V-1): lo que una fila de asignación suelta del pedido tiene en una estación, que se
    /// empaca en placas en la misma estación. Origen y destino son la estación (no se mueve de ubicación: entra a una placa), <c>Available</c>,
    /// con el lote y la asignación de la fila.</summary>
    public static WarehouseTaskLine CreatePack(Guid variantId, LotId? lotId, LocationId station, decimal quantity, Guid reservationId)
    {
        if (quantity <= 0)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "La cantidad de una línea de tarea tiene que ser mayor que cero.");
        }

        return new WarehouseTaskLine
        {
            Id = Guid.CreateVersion7(),
            VariantId = variantId,
            LotId = lotId,
            StockStatus = StockStatus.Available,
            FromLocationId = station,
            ToLocationId = station,
            QuantityPlanned = quantity,
            ReservationId = reservationId,
            Status = TaskLineStatus.Open,
        };
    }

    /// <summary>La línea de un alistamiento (spec T7 §5.7): una placa entera desde la estación, sin variante ni destino (el carril se escoge al
    /// confirmar), <c>Available</c>, planeado 1 (una placa).</summary>
    public static WarehouseTaskLine CreateStage(Guid handlingUnitId, LocationId station)
    {
        if (handlingUnitId == Guid.Empty)
        {
            throw new ArgumentException("A stage line moves a handling unit.", nameof(handlingUnitId));
        }

        return new WarehouseTaskLine
        {
            Id = Guid.CreateVersion7(),
            VariantId = null,
            HandlingUnitId = handlingUnitId,
            StockStatus = StockStatus.Available,
            FromLocationId = station,
            ToLocationId = null,
            QuantityPlanned = 1,
            Status = TaskLineStatus.Open,
        };
    }

    /// <summary>La línea de un almacenamiento dirigido de placa (spec T4b §5.1): la placa entera que la recepción dejó en el muelle, sin variante
    /// ni lote ni destino (lo sugiere el servidor al reclamar), <c>Received</c>, planeado 1 (una placa). Confirmarla lleva todo su contenido al
    /// bin en un solo lote del ledger.</summary>
    public static WarehouseTaskLine CreateHandlingUnitPutaway(Guid handlingUnitId, LocationId dock)
    {
        if (handlingUnitId == Guid.Empty)
        {
            throw new ArgumentException("A handling unit putaway line moves a handling unit.", nameof(handlingUnitId));
        }

        return new WarehouseTaskLine
        {
            Id = Guid.CreateVersion7(),
            VariantId = null,
            HandlingUnitId = handlingUnitId,
            LotId = null,
            StockStatus = StockStatus.Received,
            FromLocationId = dock,
            ToLocationId = null,
            QuantityPlanned = 1,
            Status = TaskLineStatus.Open,
        };
    }

    /// <summary>Spec T4b §5.1: la línea mueve una placa entera (la de un <c>Stage</c> o la de un <c>Putaway</c> de placa), no una variante. La de un
    /// <c>Putaway</c> de devolución (T7 §5.11) lleva variante <b>y</b> placa de origen: no es de placa.</summary>
    public bool IsHandlingUnitLine => VariantId is null && HandlingUnitId is not null;

    /// <summary>La variante de una línea que mueve una variante (todas salvo la de un <c>Stage</c>). Leerla en una línea de placa es un defecto del
    /// llamador.</summary>
    public Guid RequireVariant() =>
        VariantId ?? throw new InvalidOperationException($"Task line {Id} moves a handling unit, not a variant.");

    /// <summary>Si <paramref name="location"/> es la sugerida (o una de las sugeridas) de la línea o su destino planeado.</summary>
    public bool IsSuggested(LocationId location) =>
        ToLocationId == location || (_suggestedLocationIds?.Contains(location.Value) ?? false);

    internal void Place(int position) => Position = position;

    /// <summary>Una confirmación parcial de un reabastecimiento: la fila de la asignación viajó con lo confirmado y lo que falta quedó en
    /// el origen como otra fila (<c>Reservation.Split</c>). La línea sigue a la que se queda en el origen, que es la que su próxima
    /// confirmación va a llevar. La llama la tarea; quien confirma le pasa el id que le devolvió el ledger.</summary>
    internal void FollowReservationRest(Guid restReservationId)
    {
        if (ReservationId is null)
        {
            throw new InvalidOperationException("Only a line that carries a reservation can follow its rest.");
        }

        ReservationId = restReservationId;
    }

    /// <summary>Con sugerencias, el destino planeado es la primera; sin ellas, ninguno.</summary>
    internal void Suggest(IReadOnlyList<LocationId> locations)
    {
        _suggestedLocationIds = [.. locations.Select(location => location.Value)];
        ToLocationId = locations.Count == 0 ? null : locations[0];
    }

    /// <summary>La tarea ya validó la línea abierta, la cuenta y el lote. El lote escaneado completa una línea que no fijaba lote.</summary>
    internal void RecordCount(decimal counted, LotId? lot)
    {
        QuantityCounted = counted;
        LotId ??= lot;
        Status = TaskLineStatus.Done;
    }

    /// <summary>La tarea ya validó que la línea está abierta y que la cantidad no supera lo pendiente.</summary>
    internal void Confirm(decimal quantity)
    {
        QuantityConfirmed += quantity;
        if (Remaining == 0)
        {
            Status = TaskLineStatus.Done;
        }
    }

    /// <summary>Spec T7 §5.4 paso 3: lo empacado vuelve suelto a la estación (el error de dedo). La línea vuelve a <c>Open</c>. La tarea ya
    /// validó la cantidad.</summary>
    internal void Unconfirm(decimal quantity)
    {
        QuantityConfirmed -= quantity;
        Status = TaskLineStatus.Open;
    }

    /// <summary>De lo que faltaba sólo había una parte: la línea se cierra sin completarse. Conserva lo confirmado y ya no admite
    /// más confirmaciones.</summary>
    internal void MarkShort() => Status = TaskLineStatus.Short;

    /// <summary>Spec T6 §5.5.1: la tarea ya validó la línea abierta y la cantidad. La línea describe el paso de tomar: <c>Done</c> cuando
    /// se tomó todo lo planeado.</summary>
    internal void Take(decimal quantity)
    {
        QuantityTaken += quantity;
        if (QuantityTaken == QuantityPlanned)
        {
            Status = TaskLineStatus.Done;
        }
    }

    /// <summary>Spec T6 §5.5.3: entrega todo lo que hay en la mano. No cambia el estado de la línea: la entrega es de la tarea.</summary>
    internal decimal Deliver()
    {
        var quantity = InHand;
        QuantityConfirmed += quantity;
        return quantity;
    }

    /// <summary>DA-35 (spec T6 §5.4, D-5, todos los tipos): una línea abierta que se cancela con algo hecho (confirmado en un paso, tomado
    /// en dos) cierra <c>Short</c>, no <c>Cancelled</c>: una línea <c>Cancelled</c> nunca movió stock. El motivo queda en las dos.</summary>
    internal void Cancel(string reason)
    {
        Status = QuantityConfirmed > 0 || QuantityTaken > 0 ? TaskLineStatus.Short : TaskLineStatus.Cancelled;
        CancelReason = reason;
    }
}
