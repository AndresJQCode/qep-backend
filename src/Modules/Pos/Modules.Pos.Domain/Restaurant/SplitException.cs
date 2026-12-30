using BuildingBlocks.Domain;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>Reglas de dividir la cuenta (422, spec 913); las que nombran un campo lo marcan.</summary>
public sealed class SplitException : DomainException, IHasFieldErrors
{
    public const string ItemAlreadyPaidCode = "restaurant.split.item_already_paid";
    public const string PartsInvalidCode = "restaurant.split.parts_invalid";

    private const string AlreadyPaidMessage = "Ya está pagado. Revisa la cantidad.";

    private SplitException(string code, string message, IReadOnlyDictionary<string, string[]> fieldErrors)
        : base(code, message)
    {
        FieldErrors = fieldErrors;
    }

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }

    /// <param name="itemIndexes">La posición, desde 0, de cada plato elegido del que se pide más de lo que falta.</param>
    public static SplitException ItemAlreadyPaid(IReadOnlyCollection<int> itemIndexes) =>
        new(
            ItemAlreadyPaidCode,
            "Some items are already paid.",
            itemIndexes.ToDictionary(
                index => $"items[{index}].quantity",
                _ => new[] { AlreadyPaidMessage }));

    /// <summary>Al cancelar un plato con algo pagado: no hay campo que marcar.</summary>
    public static SplitException ItemAlreadyPaid() =>
        new(ItemAlreadyPaidCode, "The item is already paid.", new Dictionary<string, string[]>());

    public static SplitException PartsInvalid() =>
        new(
            PartsInvalidCode,
            "The check cannot be split into that many parts.",
            new Dictionary<string, string[]>
            {
                ["parts"] = ["Elige de 2 a 99 partes; cada una tiene que ser mayor que cero."],
            });
}
