namespace BuildingBlocks.Domain.Identification;

/// <summary>El NIT colombiano tal como lo piden quienes lo reciben (Siigo, el banco): sólo dígitos y sin el de verificación.</summary>
public static class ColombianNit
{
    /// <summary>Los pesos del dígito de verificación de la DIAN, desde la cifra de la derecha del número.</summary>
    private static readonly int[] CheckDigitWeights = [3, 7, 13, 17, 19, 23, 29, 37, 41, 43, 47, 53, 59, 67, 71];

    // Un guion seguido de un solo dígito al final es el de verificación. Sin él, sólo se quita el décimo dígito de un número que empieza
    // por 8 o 9 (el rango de los NIT de empresa) y cuyo último dígito cuadra con los nueve primeros; una cédula usada como NIT no se toca.
    public static string WithoutCheckDigit(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var dash = raw.LastIndexOf('-');
        if (dash >= 0 && raw[(dash + 1)..].TrimStart() is [var suffix] && char.IsAsciiDigit(suffix))
        {
            return Digits(raw[..dash]);
        }

        var digits = Digits(raw);
        return digits is ['8' or '9', _, _, _, _, _, _, _, _, var last] && last - '0' == CheckDigit(digits[..^1])
            ? digits[..^1]
            : digits;
    }

    // El algoritmo de la DIAN: la suma ponderada módulo 11; si el residuo pasa de 1, el dígito es 11 menos el residuo.
    private static int CheckDigit(string number)
    {
        var sum = 0;
        for (var position = 0; position < number.Length; position++)
        {
            sum += (number[^(position + 1)] - '0') * CheckDigitWeights[position];
        }

        var remainder = sum % 11;
        return remainder > 1 ? 11 - remainder : remainder;
    }

    private static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());
}
