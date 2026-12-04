using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Lo que una placa tiene en el ledger: un saldo distinto de cero de una clave con esa unidad (spec T7 §5.3).</summary>
public sealed record HandlingUnitContent(Guid HandlingUnitId, Guid LocationId, Guid VariantId, Guid? LotId, decimal Quantity);

/// <summary>T3b §7: el contenido de una placa con el estado de cada saldo (una placa de recepción puede tener <c>Received</c> y
/// <c>Quarantine</c>).</summary>
public sealed record HandlingUnitStatusContent(
    Guid HandlingUnitId, Guid LocationId, Guid VariantId, Guid? LotId, StockStatus Status, decimal Quantity);

/// <summary>Las placas (spec T7 §5.3). El saldo de una placa no vive en el agregado sino en <c>stock_balances</c>, que sólo escribe el ledger:
/// acá sólo se lee (<see cref="ListContentsAsync"/>).</summary>
public interface IHandlingUnitRepository
{
    void Add(HandlingUnit unit);

    /// <summary>§7: la fila de la placa con <c>FOR UPDATE</c>, antes que los saldos. <c>false</c> si no existe en el tenant. Es idempotente
    /// dentro de la transacción: el ledger la vuelve a tomar.</summary>
    Task<bool> LockAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Rastreada, para cambiarla.</summary>
    Task<HandlingUnit?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, por su id.</summary>
    Task<HandlingUnit?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, por su código (D-9).</summary>
    Task<HandlingUnit?> FindByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, las placas de un documento (<c>OutboundOrder</c> y el id del pedido de salida), por creación.</summary>
    Task<IReadOnlyList<HandlingUnit>> ListBySourceAsync(
        Guid tenantId, string sourceType, Guid sourceId, CancellationToken cancellationToken);

    /// <summary>Cuántas placas no <c>Closed</c> tiene cada documento (<c>sourceType</c>, por ids de documento), en una sola consulta. El que no tiene
    /// ninguna no viene.</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountLiveBySourceAsync(
        Guid tenantId, string sourceType, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken);

    /// <summary>Como <see cref="CountLiveBySourceAsync"/>, pero en cualquier estado (T3b: las placas que se abrieron en cada recepción).</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountBySourceAsync(
        Guid tenantId, string sourceType, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken);

    /// <summary>Los saldos distintos de cero de esas placas, leídos en la transacción de quien llama (ven lo que el ledger acaba de escribir).</summary>
    Task<IReadOnlyList<HandlingUnitContent>> ListContentsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken);

    /// <summary>Como <see cref="ListContentsAsync"/>, pero un renglón por estado: lo que la ficha de la placa dibuja (T3b §7).</summary>
    Task<IReadOnlyList<HandlingUnitStatusContent>> ListContentsByStatusAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken);
}
