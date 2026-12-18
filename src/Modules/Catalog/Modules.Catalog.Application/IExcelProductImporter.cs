namespace Modules.Catalog.Application;

/// <summary>Un rango de escala de precio (<c>Descuento {desde}-{hasta} (%)</c>), tal como lo escribe el encabezado.</summary>
public readonly record struct ProductDiscountRange(int FromUnit, int ToUnit)
{
    public override string ToString() => $"{FromUnit}-{ToUnit}";
}

/// <summary>
/// Una fila del Excel de productos, sin ninguna validación de negocio: el texto crudo y recortado de cada celda (vacío ⇒ <c>null</c>).
/// Los números y las fechas que Excel guarda como tales llegan ya como texto invariante (punto decimal). <c>RowNumber</c> es la fila
/// real del Excel (la 1 es el encabezado). Los nombres de las propiedades son los de <c>field</c> en los errores de fila
/// (<c>Code</c>, <c>Name</c>, <c>Prices.COP</c>, <c>Discounts.1-9</c>…).
/// </summary>
/// <param name="Prices">Moneda → texto de la celda de <c>Precio base {MONEDA}</c>, una entrada por cada moneda de la hoja.</param>
/// <param name="Discounts">Rango → texto de la celda de <c>Descuento {desde}-{hasta} (%)</c>, una entrada por cada rango de la hoja.</param>
public sealed record ExcelProductRow(
    int RowNumber,
    string? Code,
    string? Barcode,
    string? Name,
    string? Variant,
    string? Description,
    string? Status,
    string? TaxRate,
    string? TracksInventory,
    IReadOnlyDictionary<string, string?> Prices,
    IReadOnlyDictionary<ProductDiscountRange, string?> Discounts);

/// <summary>
/// Lo que el lector entrega: qué columnas opcionales trae el libro (una que no viene no toca lo guardado, y una que viene vacía lo
/// limpia: no es lo mismo), las monedas y los rangos de descuento de la hoja, y las filas con datos.
/// <c>Rows</c> trae a lo sumo <c>maxRows + 1</c> filas: el lector deja de leer al pasar el tope, así que una hoja de cientos de miles
/// de filas no se recorre entera sólo para contarla.
/// </summary>
public sealed record ExcelProductSheet(
    bool HasBarcode,
    bool HasVariant,
    bool HasDescription,
    bool HasStatus,
    bool HasTaxRate,
    bool HasTracksInventory,
    IReadOnlyList<string> Currencies,
    IReadOnlyList<ProductDiscountRange> DiscountRanges,
    IReadOnlyList<ExcelProductRow> Rows);

/// <summary>
/// Lee el Excel de productos (adaptador ClosedXML en Infrastructure). Sólo parseo estructural: la primera hoja, las columnas por su
/// encabezado y las filas como texto crudo; salta las filas en blanco. Un archivo que pesa de más (comprimido o descomprimido) lanza
/// <c>catalog.import.too_large</c>, uno que no abre como libro <c>catalog.import.unreadable</c> y uno cuyos encabezados no sirven
/// <c>catalog.import.header_mismatch</c>; una hoja cuya última fila usada queda muy por debajo del tope de filas (una celda suelta al final)
/// <c>catalog.import.too_many_rows</c> sin recorrerla (todos <c>CatalogDomainException</c>).
/// </summary>
public interface IExcelProductImporter
{
    ExcelProductSheet Read(Stream content, int maxRows, CancellationToken cancellationToken);
}

/// <summary>
/// Arma la plantilla <c>.xlsx</c> (adaptador ClosedXML): la hoja <c>Productos</c> con los ocho encabezados fijos y un
/// <c>Precio base {MONEDA}</c> por moneda, y la hoja <c>Valores válidos</c> con los estados, Sí / No y las tasas de impuesto, más la
/// validación de lista sobre las tres columnas que los usan.
/// </summary>
public interface IProductImportTemplateBuilder
{
    /// <param name="currencies">Los códigos de moneda, en el orden del catálogo de monedas.</param>
    /// <param name="taxRateNames">Los nombres de las tasas activas que suman (IVA), que la columna <c>Tasa de impuesto</c> admite.</param>
    byte[] Build(IReadOnlyList<string> currencies, IReadOnlyList<string> taxRateNames);
}
