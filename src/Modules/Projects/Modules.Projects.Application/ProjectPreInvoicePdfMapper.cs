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

        string Money(decimal value) => $"{currency.Symbol} {value.ToString($"N{currency.Decimals}", numbers)}";
        string Day(DateOnly date) => date.ToString(datePattern, CultureInfo.InvariantCulture);

        var issuedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(source.CreatedAt, source.TimeZone).DateTime);
        var (label, notice, watermark) = StateOf(source.Status);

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
            [new ProjectPreInvoicePdfLine(null, charge.Concept, null, null, null, Money(charge.Base))],
            ShowsHours: false,
            new ProjectPreInvoicePdfTotals(
                Gross: null,
                Advance: null,
                AdvanceTaxable: null,
                AdvanceExempt: null,
                Money(charge.Base),
                charge.TaxableBase > 0m && charge.ExemptBase > 0m ? Money(charge.TaxableBase) : null,
                charge.TaxableBase > 0m && charge.ExemptBase > 0m ? Money(charge.ExemptBase) : null,
                [new ProjectPreInvoicePdfTax("IVA", Money(charge.TaxAmount))],
                Money(charge.Total)),
            source.Account is { } account
                ? new ProjectPreInvoicePdfAccount(account.BankName, account.AccountNumber, account.Currency)
                : null);
    }

    private static string IdentificationOf(ProjectPreInvoicePdfParty party) =>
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
