using BuildingBlocks.Domain;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>
/// Regla del salón (422). Lleva el <c>id</c> de la pieza que falla para que el editor la señale, y el nombre repetido
/// además marca su campo.
/// </summary>
public sealed class RestaurantLayoutException : DomainException, IHasFieldErrors, IHasProblemExtensions
{
    private RestaurantLayoutException(
        string code,
        string message,
        IReadOnlyDictionary<string, object?> extensions,
        IReadOnlyDictionary<string, string[]>? fieldErrors = null)
        : base(code, message)
    {
        ProblemExtensions = extensions;
        FieldErrors = fieldErrors ?? new Dictionary<string, string[]>();
    }

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; }

    public static RestaurantLayoutException NameTaken(int tableIndex, Guid tableId) =>
        new(
            "restaurant.table.name_taken",
            "Another table already has that name.",
            Piece(tableId),
            new Dictionary<string, string[]> { [$"tables[{tableIndex}].name"] = ["Ya hay una mesa con ese nombre."] });

    public static RestaurantLayoutException TableInUse(Guid tableId) =>
        new("restaurant.table.in_use", "A table with an open check cannot be removed.", Piece(tableId));

    public static RestaurantLayoutException OutOfBounds(Guid pieceId) =>
        new("restaurant.layout.out_of_bounds", "A piece is outside the room.", Piece(pieceId));

    public static RestaurantLayoutException Overlap(Guid tableId, Guid otherId) =>
        new(
            "restaurant.layout.overlap",
            "A table overlaps another piece.",
            new Dictionary<string, object?> { ["id"] = tableId, ["otherId"] = otherId });

    private static Dictionary<string, object?> Piece(Guid id) => new() { ["id"] = id };
}
