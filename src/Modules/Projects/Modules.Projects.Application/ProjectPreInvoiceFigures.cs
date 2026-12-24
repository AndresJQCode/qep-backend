using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Una fila del documento de la prefactura: la de una hora (con fecha, rol, minutos e IVA) o la única de un hito o del soporte, con su
/// concepto.</summary>
public sealed record ProjectPreInvoiceFigureLine(
    DateOnly? Date, string Description, string? Role, int? Minutes, int? TaxPercentage, decimal Value);

/// <summary>Lo descontado del anticipo en este cobro, en positivo. <c>Taxable</c> y <c>Exempt</c> son <c>null</c> si todo salió de una sola
/// base.</summary>
public sealed record ProjectPreInvoiceFigureAdvance(decimal Total, decimal? Taxable, decimal? Exempt);

/// <summary>Una fila de IVA; <c>TaxPercentage</c> <c>null</c> es el IVA sin discriminar por tasa.</summary>
public sealed record ProjectPreInvoiceFigureTax(int? TaxPercentage, decimal TaxAmount);

/// <summary>
/// Qué filas y qué totales lleva el documento de la prefactura, en números: el único sitio que lo decide, para el PDF (tarjeta 660) y la página
/// pública (tarjeta 662). Un <c>null</c> es una fila que no se dibuja. No recalcula montos: los del cobro ya vienen con el anticipo
/// descontado y las líneas van sin descontar, así que <c>Gross</c> y <c>Advance</c> sólo explican la diferencia con el subtotal.
/// </summary>
public sealed record ProjectPreInvoiceFigures(
    bool ShowsHours,
    IReadOnlyList<ProjectPreInvoiceFigureLine> Lines,
    decimal? Gross,
    ProjectPreInvoiceFigureAdvance? Advance,
    decimal Subtotal,
    decimal? TaxableBase,
    decimal? ExemptBase,
    IReadOnlyList<ProjectPreInvoiceFigureTax> Taxes,
    decimal Total)
{
    public static ProjectPreInvoiceFigures Of(ProjectChargeDetailDto detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var charge = detail.Charge;

        // El documento de un cobro por horas lleva una fila por hora; el de un hito o del soporte, una sola con su concepto.
        var byHours = ProjectCharge.IsByHoursKind(Enum.Parse<ProjectChargeKind>(charge.Kind));
        var hours = byHours ? detail.Lines.Where(line => line.Included).ToList() : [];

        // Nada se resta aquí: el anticipo sólo explica la diferencia entre las líneas y el subtotal.
        var applied = detail.Advance is { AppliedHere: > 0m } here ? here : null;
        var advance = applied is null
            ? null
            : applied is { AppliedHereTaxable: > 0m, AppliedHereExempt: > 0m }
                ? new ProjectPreInvoiceFigureAdvance(applied.AppliedHere!.Value, applied.AppliedHereTaxable, applied.AppliedHereExempt)
                : new ProjectPreInvoiceFigureAdvance(applied.AppliedHere!.Value, null, null);
        var baseSplit = charge.TaxableBase > 0m && charge.ExemptBase > 0m;
        var rates = byHours ? detail.Taxes.Where(tax => tax.TaxPercentage > 0).ToList() : [];
        List<ProjectPreInvoiceFigureTax> taxes = rates.Count > 0
            ? [.. rates.Select(tax => new ProjectPreInvoiceFigureTax(tax.TaxPercentage, tax.TaxAmount))]
            : [new ProjectPreInvoiceFigureTax(null, charge.TaxAmount)];

        List<ProjectPreInvoiceFigureLine> lines = byHours
            ? [.. hours.Select(line => new ProjectPreInvoiceFigureLine(
                line.Date, $"{line.StoryKey} {line.StoryTitle}", line.RoleName, line.Minutes, line.TaxPercentage, line.Value))]
            : [new ProjectPreInvoiceFigureLine(null, charge.Concept, null, null, null, charge.Base)];

        return new ProjectPreInvoiceFigures(
            byHours,
            lines,
            advance is null ? null : hours.Sum(line => line.Value),
            advance,
            charge.Base,
            baseSplit ? charge.TaxableBase : null,
            baseSplit ? charge.ExemptBase : null,
            taxes,
            charge.Total);
    }
}
