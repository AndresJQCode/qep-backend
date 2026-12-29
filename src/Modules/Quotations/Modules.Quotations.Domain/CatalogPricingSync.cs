namespace Modules.Quotations.Domain;

/// <summary>El precio de lista, sin redondear, y la tasa vigentes de una variante en la moneda del documento (spec 903).</summary>
public sealed record CatalogLinePrice(decimal UnitPrice, int TaxPercentage);

/// <summary>Cómo estaba y cómo quedó una línea, para el historial.</summary>
public sealed record CatalogLineChange(
    string Name, decimal OldPrice, decimal NewPrice, decimal OldTax, decimal NewTax, decimal OldDiscount, decimal NewDiscount);

/// <summary>Lo que un borrador tomó del catálogo: el total antes y después y las líneas que cambiaron (spec 903 §3.5).</summary>
public sealed record CatalogPricingSync(decimal OldTotal, decimal NewTotal, IReadOnlyList<CatalogLineChange> Lines);
