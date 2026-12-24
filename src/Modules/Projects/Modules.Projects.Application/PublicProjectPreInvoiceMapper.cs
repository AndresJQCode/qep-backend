using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>De lo leído para el documento al cuerpo público (tarjeta 662). Las filas y los totales salen de
/// <see cref="ProjectPreInvoiceFigures"/>, el mismo sitio del PDF; aquí sólo se copian, campo por campo.</summary>
public static class PublicProjectPreInvoiceMapper
{
    public static PublicProjectPreInvoiceDto Map(
        ProjectPreInvoicePdfSource source,
        TenantRegionalSettings regional,
        string tenantName,
        string? logoUrl,
        string state,
        PublicProjectPreInvoiceResponseDto? response)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(regional);

        var charge = source.Detail.Charge;
        var figures = ProjectPreInvoiceFigures.Of(source.Detail);
        // Un enlace sólo existe para una prefactura enviada, y sin cuenta no se envía.
        var account = source.Account
            ?? throw new InvalidOperationException("A pre-invoice with a public link always has an account.");

        return new PublicProjectPreInvoiceDto(
            tenantName,
            logoUrl,
            state,
            new PublicPreInvoiceDocumentDto(
                source.Number,
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(source.CreatedAt, source.TimeZone).DateTime),
                PartyOf(source.Company),
                PartyOf(source.Customer),
                source.ProjectName,
                charge.Concept,
                charge.PeriodFrom,
                charge.PeriodTo,
                source.Detail.Currency,
                figures.ShowsHours,
                [.. figures.Lines.Select(line => new PublicPreInvoiceLineDto(
                    line.Date, line.Description, line.Role, line.Minutes, line.TaxPercentage, line.Value))],
                new PublicPreInvoiceTotalsDto(
                    figures.Gross,
                    figures.Advance is { } advance
                        ? new PublicPreInvoiceAdvanceDto(advance.Total, advance.Taxable, advance.Exempt)
                        : null,
                    figures.Subtotal,
                    figures.TaxableBase,
                    figures.ExemptBase,
                    [.. figures.Taxes.Select(tax => new PublicPreInvoiceTaxDto(tax.TaxPercentage, tax.TaxAmount))],
                    figures.Total),
                charge.Note),
            new PublicPreInvoiceAccountDto(account.BankName, account.AccountNumber, account.Currency),
            response,
            new PublicPreInvoiceRegionalDto(regional.TimeZone, regional.DateFormat, regional.NumberFormat));
    }

    private static PublicPreInvoicePartyDto PartyOf(ProjectPreInvoicePdfParty party)
    {
        var identification = ProjectPreInvoicePdfMapper.IdentificationOf(party);
        return new PublicPreInvoicePartyDto(party.Name, identification.Length == 0 ? null : identification);
    }
}
