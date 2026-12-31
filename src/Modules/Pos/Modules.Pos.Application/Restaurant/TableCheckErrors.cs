using BuildingBlocks.Application;
using Modules.Pos.Domain;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Los errores de las cuentas que decide la aplicación (spec 905, «Errores de las cuentas»).</summary>
internal static class TableCheckErrors
{
    public static PosDomainException TableOccupied() =>
        new("restaurant.table.occupied", "The table already has an open check.");

    public static PosDomainException TableNotFound() =>
        new("restaurant.table.not_found", "The table is not part of the floor.");

    public static PosDomainException IdConflict() =>
        new("restaurant.check.id_conflict", "The check id belongs to another check.");

    public static PosDomainException RoundIdConflict() =>
        new("restaurant.check.id_conflict", "The round id belongs to another round.");

    // 404 dentro del tenant de la ruta, como el resto del módulo.
    public static ResourceNotFoundException NotFound(Guid id) =>
        new("restaurant.check.not_found", $"Table check '{id}' was not found.");

    // El mismo código que la cuenta: el contrato no tiene uno propio para el plato.
    public static ResourceNotFoundException ItemNotFound(Guid id) =>
        new("restaurant.check.not_found", $"Check item '{id}' was not found.");
}
