using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>Lo que una confirmación de un <c>Replenish</c> hace con la asignación que viaja (spec T5 §5.5 y §5.3).</summary>
internal static class ReplenishReservations
{
    /// <summary>Si la asignación viajó a medias, la fila original se fue al bin de picking con lo confirmado y lo que falta quedó en la reserva
    /// como otra fila: la línea sigue a ésa, que es la que su próxima confirmación va a llevar.</summary>
    public static void FollowTheRest(WarehouseTask task, WarehouseTaskLine line, LedgerPosting posting)
    {
        if (task.Type == WarehouseTaskType.Replenish
            && line.ReservationId is { } carried
            && posting.ReservationRests is { } rests
            && rests.TryGetValue(carried, out var rest))
        {
            task.FollowReservationRest(line.Id, rest);
        }
    }
}
