namespace Modules.Projects.Application;

/// <summary>Una fila de la tabla del PDF de la prefactura, con cada valor ya formateado: la plantilla imprime texto, no calcula. No lleva la
/// persona ni la tarifa por hora: son datos internos que el cliente no ve.</summary>
public sealed record ProjectPreInvoicePdfLine(
    string? Date, string Description, string? Role, string? Hours, string? TaxRate, string Value);

/// <summary>Los totales del PDF en el orden en que se imprimen; los nulos no salen. No hay retenciones: van sólo en la factura.</summary>
public sealed record ProjectPreInvoicePdfTotals(
    string? Gross,
    string? Advance,
    string? AdvanceTaxable,
    string? AdvanceExempt,
    string Subtotal,
    string? TaxableBase,
    string? ExemptBase,
    IReadOnlyList<ProjectPreInvoicePdfTax> Taxes,
    string Total);

/// <summary>Una fila de IVA, ya rotulada y formateada.</summary>
public sealed record ProjectPreInvoicePdfTax(string Label, string Amount);

/// <summary>La cuenta a la que se transfiere.</summary>
public sealed record ProjectPreInvoicePdfAccount(string BankName, string AccountNumber, string Currency);

/// <summary>
/// Lo que recibe la plantilla Typst de la prefactura (tarjeta 660). Se serializa en camelCase (<c>data.number</c>, <c>data.lines</c>…): ese
/// JSON es el contrato con <c>pre-invoice.typ</c>, así que renombrar una propiedad exige tocar la plantilla.
/// </summary>
public sealed record ProjectPreInvoicePdfDocument(
    string Number,
    string IssuedOn,
    string StatusLabel,
    string? Notice,
    string? Watermark,
    ProjectsPdfLogo? Logo,
    string CompanyName,
    string CompanyIdentification,
    string CustomerName,
    string CustomerIdentification,
    string ProjectName,
    string Concept,
    string? Period,
    string Currency,
    IReadOnlyList<ProjectPreInvoicePdfLine> Lines,
    bool ShowsHours,
    ProjectPreInvoicePdfTotals Totals,
    ProjectPreInvoicePdfAccount? Account);

/// <summary>Genera el PDF de una prefactura; el adaptador (Infrastructure) pone la plantilla y el nombre del archivo.</summary>
public interface IProjectPreInvoicePdfRenderer
{
    Task<ProjectPreInvoicePdfFile> RenderAsync(ProjectPreInvoicePdfDocument document, CancellationToken cancellationToken);
}
