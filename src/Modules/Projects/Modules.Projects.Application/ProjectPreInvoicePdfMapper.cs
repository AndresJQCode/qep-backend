using System.Globalization;
using BuildingBlocks.Domain.Identification;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>La empresa o el cliente tal como el documento los nombra; sin número de documento sale sólo el nombre.</summary>
public sealed record ProjectPreInvoicePdfParty(string Name, string? DocumentType, string? DocumentNumber);

/// <summary>
/// Lo que se junta para imprimir una prefactura. Los montos, las líneas y el IVA son los del detalle del cobro, el mismo que dibuja la
/// pantalla; el número, el estado, la fecha y la cuenta son los de la prefactura.
/// </summary>
public sealed record ProjectPreInvoicePdfSource(
    long Number,
    ProjectPreInvoiceStatus Status,
    DateTimeOffset CreatedAt,
    ProjectBillingAccount? Account,
    ProjectChargeDetailDto Detail,
    string ProjectName,
    ProjectPreInvoicePdfParty Customer,
    ProjectPreInvoicePdfParty Company,
    ProjectsPdfLogo? Logo,
    TenantRegionalSettings? Regional,
    TimeZoneInfo TimeZone);

/// <summary>
/// De los datos de la prefactura al documento del PDF, con cada texto ya formateado. No recalcula montos: los lee del detalle del cobro.
/// </summary>
public static class ProjectPreInvoicePdfMapper
{
    public static ProjectPreInvoicePdfDocument Map(ProjectPreInvoicePdfSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var detail = source.Detail;
        var charge = detail.Charge;
        var numbers = RegionalNumberFormat.ToNumberFormatInfo(source.Regional?.NumberFormat);
        var currency = Currencies.Get(detail.Currency);
        var datePattern = RegionalDateFormat.Pattern(source.Regional?.DateFormat);

        var figures = ProjectPreInvoiceFigures.Of(detail);

        // Un cobro en pesos puede traer centavos (el reparto de un anticipo): si algún monto impreso los trae, todo el documento va con
        // dos decimales, para que las filas sumen lo que dice el cobro.
        decimal[] printed =
        [
            .. figures.Lines.Select(line => line.Value),
            figures.Gross ?? 0m,
            figures.Advance?.Total ?? 0m,
            figures.Advance?.Taxable ?? 0m,
            figures.Advance?.Exempt ?? 0m,
            figures.Subtotal,
            figures.TaxableBase ?? 0m,
            figures.ExemptBase ?? 0m,
            .. figures.Taxes.Select(tax => tax.TaxAmount),
            figures.Total,
        ];
        var decimals = currency.DecimalsFor(printed);

        string Money(decimal value) =>
            $"{(value < 0m ? "-" : string.Empty)}{currency.Symbol} {Math.Abs(value).ToString($"N{decimals}", numbers)}";
        string Day(DateOnly date) => date.ToString(datePattern, CultureInfo.InvariantCulture);

        var issuedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(source.CreatedAt, source.TimeZone).DateTime);
        var (label, notice, watermark) = StateOf(source.Status);

        List<ProjectPreInvoicePdfLine> lines =
        [
            .. figures.Lines.Select(line => new ProjectPreInvoicePdfLine(
                line.Date is { } date ? Day(date) : null,
                line.Description,
                line.Role,
                line.Minutes is { } minutes ? $"{minutes / 60}:{minutes % 60:00}" : null,
                line.TaxPercentage is { } rate ? $"{rate} %" : null,
                Money(line.Value))),
        ];

        return new ProjectPreInvoicePdfDocument(
            source.Number.ToString(CultureInfo.InvariantCulture),
            Day(issuedOn),
            label,
            notice,
            watermark,
            source.Logo,
            source.Company.Name,
            IdentificationOf(source.Company),
            source.Customer.Name,
            IdentificationOf(source.Customer),
            source.ProjectName,
            charge.Concept,
            charge.PeriodFrom is { } from && charge.PeriodTo is { } to ? $"{Day(from)} a {Day(to)}" : null,
            detail.Currency,
            lines,
            figures.ShowsHours,
            new ProjectPreInvoicePdfTotals(
                figures.Gross is { } worked ? Money(worked) : null,
                figures.Advance is { } advance ? Money(-advance.Total) : null,
                figures.Advance?.Taxable is { } taxable ? Money(-taxable) : null,
                figures.Advance?.Exempt is { } exempt ? Money(-exempt) : null,
                Money(figures.Subtotal),
                figures.TaxableBase is { } taxableBase ? Money(taxableBase) : null,
                figures.ExemptBase is { } exemptBase ? Money(exemptBase) : null,
                [.. figures.Taxes.Select(tax => new ProjectPreInvoicePdfTax(
                    tax.TaxPercentage is { } percentage ? $"IVA {percentage} %" : "IVA", Money(tax.TaxAmount)))],
                Money(figures.Total)),
            source.Account is { } account
                ? new ProjectPreInvoicePdfAccount(account.BankName, account.AccountNumber, account.Currency)
                : null);
    }

    /// <summary>Cómo se nombra el documento de una parte (<c>NIT 900…</c>), vacío sin número; lo usa también la página pública.</summary>
    internal static string IdentificationOf(ProjectPreInvoicePdfParty party) =>
        string.IsNullOrWhiteSpace(party.DocumentNumber)
            ? string.Empty
            : $"{(string.IsNullOrEmpty(party.DocumentType) ? string.Empty : DocumentTypeLabels.For(party.DocumentType))} {party.DocumentNumber}".Trim();

    private static (string Label, string? Notice, string? Watermark) StateOf(ProjectPreInvoiceStatus status) => status switch
    {
        ProjectPreInvoiceStatus.Generated => ("Generada", null, null),
        ProjectPreInvoiceStatus.Sent => ("Enviada", null, null),
        ProjectPreInvoiceStatus.Accepted => ("Aceptada", null, null),
        ProjectPreInvoiceStatus.ChangesRequested =>
            ("Con cambios pedidos", "El cliente pidió cambios: esta prefactura ya no es válida.", "CON CAMBIOS"),
        ProjectPreInvoiceStatus.Voided => ("Anulada", "Esta prefactura está anulada y no es válida.", "ANULADA"),
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}
