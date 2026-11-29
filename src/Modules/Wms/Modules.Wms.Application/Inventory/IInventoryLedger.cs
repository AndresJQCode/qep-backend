using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <param name="BatchId">El lote.</param>
/// <param name="MovementIds">Los movimientos que dejó, en el orden de las entradas.</param>
/// <param name="ReservationRests">Por cada asignación que viajó <b>parcialmente</b> (<c>LedgerEntry.CarriesReservation</c> con menos cantidad que la
/// fila): la que viajó, y como valor la fila nueva que quedó en el origen con lo que falta. Quien confirma un <c>Replenish</c> hace que su línea
/// siga a esa fila. Vacío o nulo si ninguna viajó a medias.</param>
public sealed record LedgerPosting(
    Guid BatchId, IReadOnlyList<Guid> MovementIds, IReadOnlyDictionary<Guid, Guid>? ReservationRests = null);

/// <summary>
/// El único escritor de movimientos y saldos (RF-020, ADR-03). Exige la transacción de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>
/// y <b>no commitea</b>: los saldos ya quedaron escritos en esa transacción y los movimientos rastreados, y el handler cierra todo
/// junto con <see cref="IWmsUnitOfWork.SaveChangesAsync"/>.
/// <para>Una sola llamada por transacción: dos lotes tomarían bloqueos de la cola antes que los de saldo del segundo, y el orden global
/// que evita los deadlocks deja de valer. Lo que deba aplicarse junto va en un solo <see cref="LedgerBatch"/>.</para>
/// <para>El dueño lo valida quien llama: el ledger no lo busca, y la FK no incluye el tenant.</para>
/// </summary>
public interface IInventoryLedger
{
    Task<LedgerPosting> PostAsync(LedgerBatch batch, CancellationToken cancellationToken);
}
