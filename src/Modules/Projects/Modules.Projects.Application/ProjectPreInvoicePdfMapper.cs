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

        // El documento de un cobro por horas lleva una fila por hora; el de un hito o del soporte, una sola con su concepto.
        var byHours = charge.Kind == nameof(ProjectChargeKind.Executed);
        var hours = byHours ? detail.Lines.Where(line => line.Included).ToList() : [];

        // Los montos del cobro ya vienen con el anticipo descontado: las filas de arriba del subtotal sólo explican la diferencia con
        // las líneas, que van sin descontar. Nada se resta aquí.
        var advance = detail.Advance is { AppliedHere: > 0m } applied ? applied : null;
        decimal? gross = advance is null ? null : hours.Sum(line => line.Value);
        var advanceSplit = advance is { AppliedHereTaxable: > 0m, AppliedHereExempt: > 0m };
        var baseSplit = charge.TaxableBase > 0m && charge.ExemptBase > 0m;
        var rates = byHours ? detail.Taxes.Where(tax => tax.TaxPercentage > 0).ToList() : [];
        List<(string Label, decimal Amount)> taxes = rates.Count > 0
            ? [.. rates.Select(tax => ($"IVA {tax.TaxPercentage} %", tax.TaxAmount))]
            : [("IVA", charge.TaxAmount)];

        // Un cobro en pesos puede traer centavos (el reparto de un anticipo): si algún monto impreso los trae, todo el documento va con
        // dos decimales, para que las filas sumen lo que dice el cobro.
        decimal[] printed =
        [
            .. hours.Select(line => line.Value),
            gross ?? 0m,
            advance?.AppliedHere ?? 0m,
            advanceSplit ? advance!.AppliedHereTaxable!.Value : 0m,
            advanceSplit ? advance!.AppliedHereExempt!.Value : 0m,
            charge.Base,
            baseSplit ? charge.TaxableBase : 0m,
            baseSplit ? charge.ExemptBase : 0m,
            .. taxes.Select(tax => tax.Amount),
            charge.Total,
        ];
        var decimals = printed.Any(value => value != decimal.Truncate(value)) ? Math.Max(currency.Decimals, 2) : currency.Decimals;

        string Money(decimal value) =>
            $"{(value < 0m ? "-" : string.Empty)}{currency.Symbol} {Math.Abs(value).ToString($"N{decimals}", numbers)}";
        string Day(DateOnly date) => date.ToString(datePattern, CultureInfo.InvariantCulture);

        var issuedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(source.CreatedAt, source.TimeZone).DateTime);
        var (label, notice, watermark) = StateOf(source.Status);

        List<ProjectPreInvoicePdfLine> lines = byHours
            ? [.. hours.Select(line => new ProjectPreInvoicePdfLine(
                Day(line.Date),
                $"{line.StoryKey} {line.StoryTitle}",
                line.RoleName,
                $"{line.Minutes / 60}:{line.Minutes % 60:00}",
                $"{line.TaxPercentage} %",
                Money(line.Value)))]
            : [new ProjectPreInvoicePdfLine(null, charge.Concept, null, null, null, Money(charge.Base))];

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
            byHours,
            new ProjectPreInvoicePdfTotals(
                gross is { } worked ? Money(worked) : null,
                advance is null ? null : Money(-advance.AppliedHere!.Value),
                advanceSplit ? Money(-advance!.AppliedHereTaxable!.Value) : null,
                advanceSplit ? Money(-advance!.AppliedHereExempt!.Value) : null,
                Money(charge.Base),
                baseSplit ? Money(charge.TaxableBase) : null,
                baseSplit ? Money(charge.ExemptBase) : null,
                [.. taxes.Select(tax => new ProjectPreInvoicePdfTax(tax.Label, Money(tax.Amount)))],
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
