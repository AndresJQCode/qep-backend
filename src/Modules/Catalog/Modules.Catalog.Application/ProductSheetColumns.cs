using System.Globalization;
using System.Text.RegularExpressions;

namespace Modules.Catalog.Application;

/// <summary>
/// Los encabezados del Excel del catálogo, en un solo lugar para la exportación (<c>ClosedXmlProductExportBuilder</c>) y la importación
/// (tarjeta 549): así un libro exportado se puede editar y volver a subir, y los dos lados no divergen sin que nada se ponga rojo.
/// Los ocho fijos, los tres formatos con parámetro (<c>Precio base {MONEDA}</c>, <c>Descuento {desde}-{hasta} (%)</c> y
/// <c>Final {desde}-{hasta} {MONEDA}</c>), las hojas, el nombre de la plantilla y los topes de la importación.
/// </summary>
public static partial class ProductSheetColumns
{
    public const string DataSheetName = "Productos";

    public const string ValuesSheetName = "Valores válidos";

    public const string TemplateFileName = "plantilla-productos.xlsx";

    /// <summary>Filas con datos que admite un archivo (D-c de la tarjeta 549).</summary>
    public const int MaxRows = 1000;

    /// <summary>Lo que se admite subir (D-c de la tarjeta 549).</summary>
    public const long MaxSizeInBytes = 10 * 1024 * 1024;

    public const string Code = "Código";
    public const string Barcode = "Código de barras";
    public const string ProductName = "Producto";
    public const string VariantName = "Variante";
    public const string Description = "Descripción";
    public const string Status = "Estado";
    public const string TaxRate = "Tasa de impuesto";
    public const string TracksInventory = "Maneja inventario";

    /// <summary>Los textos de <see cref="Status"/>.</summary>
    public const string Active = "Activo";
    public const string Inactive = "Inactivo";

    /// <summary>Los textos de <see cref="TracksInventory"/>. La importación acepta también «Si», sin tilde.</summary>
    public const string Yes = "Sí";
    public const string YesWithoutAccent = "Si";
    public const string No = "No";

    /// <summary>El formato numérico de las celdas de descuento: sin ceros de más («10», «7.5»).</summary>
    public const string DiscountNumberFormat = "0.##";

    /// <summary>Los títulos de las columnas de «Valores válidos».</summary>
    public const string StatusValuesTitle = "Estado";
    public const string YesNoValuesTitle = "Sí / No";
    public const string TaxRateValuesTitle = "Tasas de impuesto";

    /// <summary>Los ocho encabezados fijos, en el orden en que la exportación los escribe.</summary>
    public static IReadOnlyList<string> FixedHeaders { get; } =
        [Code, Barcode, ProductName, VariantName, Description, Status, TaxRate, TracksInventory];

    public static string BasePrice(string currency) => string.Create(CultureInfo.InvariantCulture, $"Precio base {currency}");

    public static string Discount(int fromUnit, int toUnit) =>
        string.Create(CultureInfo.InvariantCulture, $"Descuento {fromUnit}-{toUnit} (%)");

    public static string Final(int fromUnit, int toUnit, string currency) =>
        string.Create(CultureInfo.InvariantCulture, $"Final {fromUnit}-{toUnit} {currency}");

    /// <summary>
    /// <c>Precio base {MONEDA}</c>, sin distinguir mayúsculas ni espacios de más. Devuelve el texto de la moneda en mayúsculas, sin
    /// decidir si el catálogo la soporta: eso lo dice quien lee el libro.
    /// </summary>
    public static bool TryParseBasePrice(string? header, out string currency)
    {
        currency = string.Empty;
        if (header is null || BasePriceHeader().Match(header.Trim()) is not { Success: true } match)
        {
            return false;
        }

        currency = match.Groups["currency"].Value.Trim().ToUpperInvariant();
        return true;
    }

    /// <summary>
    /// <c>Descuento {desde}-{hasta} (%)</c> con un rango que sube y empieza en 1 (el de <c>PriceScale</c>). Falso para cualquier otro
    /// encabezado, incluido uno que empieza igual pero está mal formado (<see cref="IsDiscountHeader"/> los distingue).
    /// </summary>
    public static bool TryParseDiscount(string? header, out int fromUnit, out int toUnit)
    {
        fromUnit = 0;
        toUnit = 0;
        if (header is null || DiscountHeader().Match(header.Trim()) is not { Success: true } match
            || !int.TryParse(match.Groups["from"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var from)
            || !int.TryParse(match.Groups["to"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var to)
            || from < 1
            || to <= from)
        {
            return false;
        }

        fromUnit = from;
        toUnit = to;
        return true;
    }

    /// <summary>El encabezado es de la familia de los descuentos (empieza por «Descuento»), bien formado o no.</summary>
    public static bool IsDiscountHeader(string? header) =>
        header is not null && header.Trim().StartsWith("Descuento", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>Final {desde}-{hasta} {MONEDA}</c>: la columna derivada de la exportación, que la importación ignora.</summary>
    public static bool IsFinal(string? header) => header is not null && FinalHeader().IsMatch(header.Trim());

    [GeneratedRegex(@"^Precio base\s+(?<currency>\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BasePriceHeader();

    [GeneratedRegex(@"^Descuento\s+(?<from>\d{1,9})-(?<to>\d{1,9})\s*\(%\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiscountHeader();

    [GeneratedRegex(@"^Final\s+\d{1,9}-\d{1,9}\s+\S+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FinalHeader();
}
