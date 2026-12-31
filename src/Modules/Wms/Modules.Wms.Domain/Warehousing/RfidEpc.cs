using System.Globalization;

namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// El número que entrega una etiqueta RFID (EPC): hexadecimal, de 4 a 124 caracteres y múltiplo de 4 (palabras de 16 bits). Se
/// guarda en mayúsculas. Es la única regla de formato: el validador y la entidad preguntan aquí.
/// </summary>
public static class RfidEpc
{
    public const int MinLength = 4;
    public const int MaxLength = 124;
    public const int GroupLength = 4;

    /// <summary>Lo que se le dice a quien manda un EPC mal formado: la entidad y el validador usan el mismo texto.</summary>
    public static readonly string FormatMessage = string.Create(
        CultureInfo.InvariantCulture,
        $"The EPC must be {MinLength} to {MaxLength} hexadecimal characters, in groups of {GroupLength}.");

    // Sin Trim y sólo dígitos ASCII: un lector no manda espacios, y aceptarlos escondería un envío roto.
    public static bool IsValid(string? value) =>
        value is { Length: >= MinLength and <= MaxLength }
        && value.Length % GroupLength == 0
        && value.All(char.IsAsciiHexDigit);

    public static string Normalize(string value) =>
        IsValid(value)
            ? value.ToUpperInvariant()
            : throw new ArgumentException(FormatMessage, nameof(value));

    /// <summary>Los EPC distintos, normalizados y en el orden de su primera aparición.</summary>
    public static IReadOnlyList<string> Distinct(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return [.. values.Select(Normalize).Distinct(StringComparer.Ordinal)];
    }
}
