namespace Modules.Wms.Application;

public sealed record BalanceChangeKey(Guid TenantId, Guid OwnerId, Guid WarehouseId, Guid VariantId);

// CA1711: el analizador asume que «Queue» implica heredar de System.Collections.Queue; acá es el nombre de la tabla del spec.
#pragma warning disable CA1711
/// <summary>Qué saldos cambiaron, agregado por <c>(dueño, bodega, variante)</c>: de acá sale <c>wms.balance.changed.v1</c>.</summary>
public interface IBalanceChangeQueue
#pragma warning restore CA1711
{
    /// <summary>Corre en la transacción del llamador, como última escritura del lote, y deja las filas bloqueadas hasta el commit. Sin
    /// claves no ejecuta nada.</summary>
    Task EnqueueAsync(IReadOnlyCollection<BalanceChangeKey> keys, CancellationToken ct);

    /// <summary>Anota claves sin tocar la base: el ledger y las reservas de demanda las acumulan y <see cref="EnqueueStagedAsync"/> las
    /// encola todas juntas, una sola vez y en orden estable, al guardar la unidad de trabajo. Así la cola es el último bloqueo de la
    /// transacción aunque ésta llame al ledger varias veces (spec T5 §6.6): encolar en cada llamada retenía la fila entre una llamada y
    /// la siguiente, y otra transacción que ya tenía los saldos de la segunda formaba un ciclo (40P01).</summary>
    void Stage(IEnumerable<BalanceChangeKey> keys);

    /// <summary>Encola lo anotado en un solo <c>INSERT</c> ordenado y lo olvida. Sin nada anotado no ejecuta nada.</summary>
    Task EnqueueStagedAsync(CancellationToken ct);

    /// <summary>Olvida lo anotado sin encolarlo: una transacción nueva, o una que se deshace, no deja claves para la siguiente.</summary>
    void ClearStaged();

    /// <summary>Saca de la cola hasta <paramref name="max"/> claves, las más viejas primero. Es un <c>DELETE</c>: quien llama abre la
    /// transacción si quiere que un fallo posterior las devuelva.</summary>
    Task<IReadOnlyList<BalanceChangeKey>> DequeueAllAsync(int max, CancellationToken ct);
}
