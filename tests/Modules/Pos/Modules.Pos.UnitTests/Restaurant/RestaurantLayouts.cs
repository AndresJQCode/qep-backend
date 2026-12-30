using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Piezas de prueba del salón: medidas en metros y centro en (x, z).</summary>
internal static class RestaurantLayouts
{
    public static readonly HashSet<Guid> NoneOccupied = [];

    public static DiningZoneInput Zone(decimal x, decimal z, decimal width = 4m, decimal depth = 4m, string name = "Terraza") =>
        new(Guid.CreateVersion7(), name, x, z, width, depth, FloorStyle.Terrace);

    public static DiningTableInput Table(
        string name, decimal x, decimal z, decimal width = 0.95m, decimal depth = 0.95m, decimal rotation = 0m) =>
        new(Guid.CreateVersion7(), name, 4, TableShape.Square, x, z, width, depth, rotation);

    public static FloorElementInput Element(
        FloorElementKind kind, decimal x, decimal z, decimal width = 0.95m, decimal depth = 0.95m, decimal rotation = 0m) =>
        new(Guid.CreateVersion7(), kind, null, x, z, width, depth, rotation);

    public static FloorLayoutInput Layout(
        IReadOnlyList<DiningTableInput>? tables = null,
        IReadOnlyList<DiningZoneInput>? zones = null,
        IReadOnlyList<FloorElementInput>? elements = null,
        decimal width = 18m,
        decimal length = 12m) =>
        new(width, length, zones ?? [], tables ?? [], elements ?? []);
}
