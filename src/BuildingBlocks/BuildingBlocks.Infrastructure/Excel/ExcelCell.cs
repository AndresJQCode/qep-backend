using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace BuildingBlocks.Infrastructure.Excel;

/// <summary>
/// Lee una celda de Excel como texto invariante, para los importadores que sólo hacen parseo estructural (Hr, Payroll y ServiceContracts).
/// Una fecha o un número que Excel guarda como tales salen en texto invariante (<c>yyyy-MM-dd</c>, punto decimal): el texto formateado
/// depende de la configuración regional de quien hizo el archivo.
/// </summary>
public static partial class ExcelCell
{
    private const int MaxPaddedFormatLength = 20;

    [GeneratedRegex("^0+$")]
    private static partial Regex DigitsOnlyFormat();

    /// <summary>El texto recortado de la celda, o <c>null</c> si queda vacío.</summary>
    public static string? ReadText(IXLCell cell)
    {
        var raw = cell.DataType switch
        {
            XLDataType.DateTime => DateOnly.FromDateTime(cell.GetDateTime()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            // Un formato de sólo ceros («00001234», «0») es el texto que la persona ve: conserva los ceros a la izquierda. El resto se
            // lee como número invariante, porque un formato de moneda o fecha regional no lo entiende el parser.
            // El tope: un long tiene a lo sumo 19 dígitos; un libro hostil con un formato de miles de ceros no amplifica la memoria del relleno.
            XLDataType.Number when cell.Style.NumberFormat.Format.Length <= MaxPaddedFormatLength && DigitsOnlyFormat().IsMatch(cell.Style.NumberFormat.Format) => PaddedDigits(cell),
            XLDataType.Number => cell.GetDouble().ToString("0.##########", CultureInfo.InvariantCulture),
            _ => cell.GetString(),
        };
        var trimmed = raw.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    // El formateo de ClosedXML redondea a 15 cifras significativas; un entero exacto (hasta 2^53) se rellena a mano para no alterar una cuenta.
    // Un valor con decimales no es un código: un formato «0» sólo lo muestra redondeado (19,99 se vería «20»), pero lo guardado es 19,99,
    // así que sale como número invariante.
    private static string PaddedDigits(IXLCell cell)
    {
        var value = cell.GetDouble();
        if (value != Math.Floor(value))
        {
            return value.ToString("0.##########", CultureInfo.InvariantCulture);
        }

        return value is >= 0 and < 9_007_199_254_740_992
            ? ((long)value).ToString(CultureInfo.InvariantCulture).PadLeft(cell.Style.NumberFormat.Format.Length, '0')
            : cell.GetFormattedString();
    }
}
