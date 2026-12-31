using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

public interface IRestaurantSettingsRepository
{
    /// <summary>Nulo si el tenant nunca guardó. Con <paramref name="forUpdate"/>, la fila queda retenida hasta el fin de la
    /// transacción.</summary>
    Task<RestaurantSettings?> FindAsync(Guid tenantId, bool forUpdate, CancellationToken cancellationToken);

    void Add(RestaurantSettings settings);
}
