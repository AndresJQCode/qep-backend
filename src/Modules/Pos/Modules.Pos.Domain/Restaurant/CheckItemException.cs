using BuildingBlocks.Domain;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>Reglas de los platos (422) que además marcan el campo que falla.</summary>
public sealed class CheckItemException : DomainException, IHasFieldErrors
{
    private const string UnavailableMessage = "Este producto no está disponible. Quítalo o elige otro.";

    private CheckItemException(string code, string message, IReadOnlyDictionary<string, string[]> fieldErrors)
        : base(code, message)
    {
        FieldErrors = fieldErrors;
    }

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }

    /// <param name="itemIndexes">La posición, desde 0, de cada plato de la comanda que no se puede vender.</param>
    public static CheckItemException ProductUnavailable(IReadOnlyCollection<int> itemIndexes) =>
        new(
            "restaurant.item.product_unavailable",
            "Some products cannot be sold.",
            itemIndexes.ToDictionary(
                index => $"items[{index}].variantId",
                _ => new[] { UnavailableMessage }));

    public static CheckItemException ReasonRequired() =>
        new(
            "restaurant.item.reason_required",
            "A cancellation reason is required.",
            new Dictionary<string, string[]> { ["reason"] = ["Escribe el motivo de la cancelación."] });
}
