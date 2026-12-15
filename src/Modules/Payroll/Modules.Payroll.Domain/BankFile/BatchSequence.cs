namespace Modules.Payroll.Domain.BankFile;

/// <summary>Secuencia de lote: el carácter (A-Z o 0-9) que distingue los envíos de un mismo día.</summary>
public readonly record struct BatchSequence
{
    private BatchSequence(char value) => Value = value;

    public char Value { get; }

    /// <summary>Sólo un carácter en mayúscula o una cifra: una minúscula no se corrige en silencio.</summary>
    public static bool TryParse(string? text, out BatchSequence sequence)
    {
        if (text is [var character] && (char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character)))
        {
            sequence = new BatchSequence(character);
            return true;
        }

        sequence = default;
        return false;
    }
}
