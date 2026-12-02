using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>Lo que una confirmación de un <c>Replenish</c> o una toma de un <c>Pick</c> (T6, V-19) hace con la asignación que viaja (spec
/// T5 §5.5 y §5.3).</summary>
internal static class ReplenishReservations
{
    /// <summary>Si la asignación viajó a medias, la fila original se fue con lo movido y lo que falta quedó en el origen como otra fila: la
    /// línea sigue a ésa, que es la que su próxima acción va a llevar. Vale para toda línea con asignación (V-19).</summary>
    public static void FollowTheRest(WarehouseTask task, WarehouseTaskLine line, LedgerPosting posting)
    {
        if (line.ReservationId is { } carried
            && posting.ReservationRests is { } rests
            && rests.TryGetValue(carried, out var rest))
        {
            task.FollowReservationRest(line.Id, rest);
        }
    }
}
