using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 903 §3.5: lo que el historial cuenta cuando un borrador toma el catálogo.</summary>
public sealed class CatalogPricingHistoryTests
{
    private static CatalogLineChange Line(
        string name = "Camiseta – M", decimal oldPrice = 119_000m, decimal newPrice = 130_900m,
        decimal oldTax = 19m, decimal newTax = 19m, decimal oldDiscount = 0m, decimal newDiscount = 0m) =>
        new(name, oldPrice, newPrice, oldTax, newTax, oldDiscount, newDiscount);

    private static string Describe(decimal oldTotal, decimal newTotal, params CatalogLineChange[] lines) =>
        CatalogPricingHistory.Describe(new CatalogPricingSync(oldTotal, newTotal, lines), HistoryFormat.Colombian);

    [Fact]
    public void NamesTheTotalFirst() =>
        Assert.Equal(
            "Se actualizó con el catálogo: el total pasó de 119.000 a 130.900. Camiseta – M: precio 119.000 → 130.900.",
            Describe(119_000m, 130_900m, Line()));

    [Fact]
    public void NamesOnlyWhatChanged() =>
        Assert.Equal(
            "Se actualizó con el catálogo: el total pasó de 200 a 190. " +
            "Gorra: IVA 19 % → 5 %; Medias: descuento 0 % → 10 %; Gorro: precio 10 → 12, IVA 19 % → 0 %.",
            Describe(
                200m, 190m,
                Line("Gorra", newPrice: 119_000m, newTax: 5m),
                Line("Medias", newPrice: 119_000m, newDiscount: 10m),
                Line("Gorro", oldPrice: 10m, newPrice: 12m, newTax: 0m),
                Line("Sin cambios", newPrice: 119_000m)));

    [Fact]
    public void CutsWholeLinesAndCountsTheRest()
    {
        var lines = Enumerable.Range(1, 30).Select(index => Line($"Producto {index}")).ToArray();

        var text = Describe(119_000m, 130_900m, lines);

        Assert.True(text.Length <= QuotationChangeSummary.MaxLength, text);
        var shown = lines.Count(line => text.Contains($"{line.Name}: precio 119.000 → 130.900", StringComparison.Ordinal));
        Assert.InRange(shown, 1, 29);
        Assert.EndsWith($"precio 119.000 → 130.900; y {30 - shown} productos más.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AVeryLongNameStillFits()
    {
        var text = Describe(119_000m, 130_900m, Line(new string('x', 900)), Line("Gorra"));

        Assert.True(text.Length <= QuotationChangeSummary.MaxLength, text);
        Assert.Contains("…: precio 119.000 → 130.900", text, StringComparison.Ordinal);
        Assert.Contains("Gorra: precio", text, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutATotalChangeItListsTheLines() =>
        Assert.Equal(
            "Se actualizó con el catálogo: Camiseta – M: precio 119.000 → 130.900.",
            Describe(100m, 100m, Line()));
}
