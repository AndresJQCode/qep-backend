using System.Diagnostics.CodeAnalysis;

namespace BuildingBlocks.Domain.Colors;

/// <summary>
/// La forma <c>#RRGGBB</c> que comparten los colores de la tienda (Store) y los Colores de la empresa (Tenancy):
/// seis dígitos hexadecimales ASCII, sin espacios ni alfa. Lo que se guarda va en mayúsculas.
/// </summary>
public static class HexColor
{
    /// <summary>Normaliza a mayúsculas. Cualquier otra forma, también <c>null</c> o vacío, da <c>false</c>.</summary>
    public static bool TryNormalize(string? value, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (value is not { Length: 7 } || value[0] != '#')
        {
            return false;
        }

        foreach (var c in value.AsSpan(1))
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        normalized = value.ToUpperInvariant();
        return true;
    }
}
