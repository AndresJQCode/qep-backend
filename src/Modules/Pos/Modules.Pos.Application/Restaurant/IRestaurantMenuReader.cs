namespace Modules.Pos.Application.Restaurant;

/// <summary>Catalog → Pos (adaptador en Bootstrapper): los productos que hoy se pueden pedir, sólo lo que la IA necesita para
/// reconocerlos.</summary>
public interface IRestaurantMenuReader
{
    Task<IReadOnlyList<RestaurantMenuProduct>> ListAsync(
        Guid tenantId, string currency, int limit, CancellationToken cancellationToken);
}

/// <param name="Name">El nombre visible de la variante, el mismo de la cuadrícula y del tiquete.</param>
/// <param name="CategoryName">La categoría directa, o nulo.</param>
public sealed record RestaurantMenuProduct(Guid VariantId, string Name, string? CategoryName);
