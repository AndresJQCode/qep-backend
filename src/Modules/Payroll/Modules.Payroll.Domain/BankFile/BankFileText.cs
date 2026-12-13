using BuildingBlocks.Domain.Identification;

namespace Modules.Payroll.Domain.BankFile;

/// <summary>El texto y los números tal como van en el archivo plano: ASCII, de ancho fijo.</summary>
public static class BankFileText
{
    /// <summary>
    /// Mayúsculas sin tildes; todo lo que no sea <c>A-Z</c> o <c>0-9</c> pasa a espacio (así <c>S.A.S.</c> queda <c>S A S</c> y
    /// conserva el corte de palabra con el que el banco compara el nombre), truncado y relleno con espacios hasta <paramref name="width"/>.
    /// </summary>
    public static string Name(string? text, int width)
    {
        var upper = (PayrollText.Fold(text) ?? string.Empty).ToUpperInvariant();
        var safe = new string(upper.Select(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character)
            ? character
            : ' ').ToArray());
        var collapsed = string.Join(' ', safe.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length > width ? collapsed[..width] : collapsed.PadRight(width);
    }

    /// <summary>Con ceros a la izquierda. Nunca corta: un número más largo que el campo es un error de programación.</summary>
    public static string Number(string digits, int width)
    {
        ArgumentNullException.ThrowIfNull(digits);
        return digits.Length > width
            ? throw new InvalidOperationException($"Un número de {digits.Length} cifras no cabe en {width}.")
            : digits.PadLeft(width, '0');
    }

    /// <summary>Las cifras de un número escrito con separadores; <c>null</c> si tiene otra cosa, no tiene cifras o pasa de
    /// <paramref name="maxLength"/>.</summary>
    public static string? Digits(string? text, int maxLength)
    {
        if (!DocumentNumberFormat.IsNumeric(text))
        {
            return null;
        }

        var digits = new string(text!.Where(char.IsAsciiDigit).ToArray());
        return digits.Length > maxLength ? null : digits;
    }
}
