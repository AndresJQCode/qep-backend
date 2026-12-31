using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

/// <summary>El candado de fila sobre el salón (spec 905, «Concurrencia»). El orden es siempre salón y después cuenta.</summary>
public enum FloorLock
{
    None,
    Share,
    Update,
}

public interface IFloorRepository
{
    /// <summary>
    /// El salón con sus piezas, o <c>null</c> si el tenant nunca guardó. Con candado necesita una transacción abierta.
    /// </summary>
    Task<Floor?> FindAsync(Guid tenantId, FloorLock rowLock, CancellationToken cancellationToken);

    /// <summary>El nombre que la mesa tiene hoy, o <c>null</c> si no está en el salón.</summary>
    Task<string?> FindTableNameAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken);

    void Add(Floor floor);
}
