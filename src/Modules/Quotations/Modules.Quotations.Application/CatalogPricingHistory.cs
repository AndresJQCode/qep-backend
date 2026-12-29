using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// El texto del historial de un borrador que tomó el catálogo (spec 903 §3.5). El total va primero para que el límite de la fila
/// no lo corte, y las líneas entran enteras: las que no caben se cuentan al final.
/// </summary>
internal static class CatalogPricingHistory
{
    // Con el nombre acotado siempre cabe al menos una línea después del total.
    private const int MaxNameLength = 100;

    public static string Describe(CatalogPricingSync sync, HistoryFormat format)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(format);
        var head = sync.OldTotal == sync.NewTotal
            ? "Se actualizó con el catálogo"
            : $"Se actualizó con el catálogo: el total pasó de {format.Number(sync.OldTotal)} a {format.Number(sync.NewTotal)}";
        var lines = sync.Lines.Select(line => Line(line, format)).OfType<string>().ToArray();
        if (lines.Length == 0)
        {
            return head + ".";
        }

        head += sync.OldTotal == sync.NewTotal ? ": " : ". ";
        for (var shown = lines.Length; shown > 0; shown--)
        {
            var left = lines.Length - shown;
            var closing = left switch
            {
                0 => ".",
                1 => "; y 1 producto más.",
                _ => $"; y {left} productos más.",
            };
            var text = head + string.Join("; ", lines.Take(shown)) + closing;
            if (text.Length <= QuotationChangeSummary.MaxLength)
            {
                return text;
            }
        }

        return head.TrimEnd(' ', ':', '.') + ".";
    }

    // Sólo lo que cambió; null si la línea no tiene nada que contar.
    private static string? Line(CatalogLineChange line, HistoryFormat format)
    {
        var parts = new List<string>();
        if (line.OldPrice != line.NewPrice)
        {
            parts.Add($"precio {format.Number(line.OldPrice)} → {format.Number(line.NewPrice)}");
        }

        if (line.OldTax != line.NewTax)
        {
            parts.Add($"IVA {format.Percentage(line.OldTax)} → {format.Percentage(line.NewTax)}");
        }

        if (line.OldDiscount != line.NewDiscount)
        {
            parts.Add($"descuento {format.Percentage(line.OldDiscount)} → {format.Percentage(line.NewDiscount)}");
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var name = line.Name.Length <= MaxNameLength ? line.Name : line.Name[..(MaxNameLength - 1)] + "…";
        return $"{name}: {string.Join(", ", parts)}";
    }
}
