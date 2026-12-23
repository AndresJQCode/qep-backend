using Modules.Catalog.Application;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// Los encabezados que la exportación escribe y la importación lee (tarjeta 549): una sola definición para los dos lados, así un
/// libro exportado se puede editar y volver a subir.
/// </summary>
public sealed class ProductSheetColumnsTests
{
    [Fact]
    public void ParsesPriceDiscountAndFinalHeaders()
    {
        Assert.True(ProductSheetColumns.TryParseBasePrice("Precio base COP", out var currency));
        Assert.Equal("COP", currency);

        Assert.True(ProductSheetColumns.TryParseDiscount("Descuento 1-9 (%)", out var from, out var to));
        Assert.Equal((1, 9), (from, to));

        // Las columnas derivadas se reconocen para ignorarlas.
        Assert.True(ProductSheetColumns.IsFinal("Final 1-9 USD"));
        Assert.False(ProductSheetColumns.TryParseDiscount("Final 1-9 USD", out _, out _));
        Assert.False(ProductSheetColumns.TryParseBasePrice("Final 1-9 USD", out _));

        // Un rango que no sube (9-1) o que empieza en cero no es un rango válido.
        Assert.False(ProductSheetColumns.TryParseDiscount("Descuento 9-1 (%)", out _, out _));
        Assert.False(ProductSheetColumns.TryParseDiscount("Descuento 0-9 (%)", out _, out _));
    }

    [Fact]
    public void RecognizesHeadersWithoutRegardToCaseOrSurroundingSpaces()
    {
        Assert.True(ProductSheetColumns.TryParseBasePrice("  precio base usd ", out var currency));
        Assert.Equal("USD", currency);
        Assert.True(ProductSheetColumns.TryParseDiscount(" DESCUENTO 10-19 (%) ", out var from, out var to));
        Assert.Equal((10, 19), (from, to));
    }

    [Fact]
    public void TellsAMalformedDiscountFromAHeaderThatIsNotADiscountAtAll()
    {
        Assert.True(ProductSheetColumns.IsDiscountHeader("Descuento 9-1 (%)"));
        Assert.True(ProductSheetColumns.IsDiscountHeader("Descuento mayorista"));
        Assert.False(ProductSheetColumns.IsDiscountHeader("Observaciones"));
        Assert.False(ProductSheetColumns.IsDiscountHeader(null));
    }

    [Fact]
    public void BuildsTheHeadersTheExportWrites()
    {
        Assert.Equal("Precio base COP", ProductSheetColumns.BasePrice("COP"));
        Assert.Equal("Descuento 10-19 (%)", ProductSheetColumns.Discount(10, 19));
        Assert.Equal("Final 10-19 USD", ProductSheetColumns.Final(10, 19, "USD"));
        Assert.Equal(
            ["Código", "Código de barras", "Producto", "Variante", "Descripción", "Estado", "Tasa de impuesto", "Maneja inventario"],
            ProductSheetColumns.FixedHeaders);
    }

    [Fact]
    public void BuiltHeadersParseBackToWhatWentIn()
    {
        Assert.True(ProductSheetColumns.TryParseBasePrice(ProductSheetColumns.BasePrice("EUR"), out var currency));
        Assert.Equal("EUR", currency);
        Assert.True(ProductSheetColumns.TryParseDiscount(ProductSheetColumns.Discount(20, 49), out var from, out var to));
        Assert.Equal((20, 49), (from, to));
        Assert.True(ProductSheetColumns.IsFinal(ProductSheetColumns.Final(20, 49, "EUR")));
    }
}
