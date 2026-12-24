using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Identification;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// La parte facturada y las retenciones de un cobro de proyecto (spec 2026-12-23, tarjeta 676). Con cotización, la precedencia de un pedido y
/// las tasas de su fuente vigente con su municipio; en un proyecto en blanco, la ficha del cliente y las de un pedido que nace sin cotización
/// (<see cref="OrderCustomerWithholdings"/>) con la empresa que factura. La base es la del cobro y la unidad tributaria, la de hoy. Sólo lee.
/// </summary>
public sealed class ExternalProjectInvoicingService(
    IQuotationRepository quotations,
    IQuotationCustomerLookup customerLookup,
    ITenantDirectory tenantDirectory,
    IQuotationCompanyLookup companyLookup,
    IQuotationWithholdingLookup withholdingLookup) : IExternalProjectInvoicing
{
    public async Task<ExternalProjectInvoicing> GetAsync(ExternalProjectInvoicingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var quotation = request.QuotationId is { } quotationId
            ? await quotations.FindUntrackedAsync(request.TenantId, new QuotationId(quotationId), cancellationToken)
                ?? throw new InvalidOperationException($"The quotation '{quotationId}' of a project charge does not exist.")
            : null;
        var billing = quotation?.Billing?.ToDetails();
        var finalConsumer = quotation?.BillsToFinalConsumer ?? false;
        var party = await BilledPartyResolver.ResolveAsync(
            customerLookup, request.TenantId, request.CustomerId, finalConsumer, billing, quotation?.Billing?.IsCountryPending == true,
            quotation?.BillingUsesBusinessName ?? false, cancellationToken);

        var missing = CustomerMissing(party);
        if (await PersonTypeMissingAsync(request, finalConsumer, billing, cancellationToken))
        {
            missing.Add(BilledPersonTypeRequired.Code);
        }

        // El tope de la factura simplificada, con el código con que un pedido lo dice.
        if (finalConsumer && FinalConsumers.For(quotation!.BillingAccount?.Country).IsOverLimit(request.Total, request.Currency))
        {
            missing.Add(Order.FinalConsumerOverLimitCode);
        }

        return new ExternalProjectInvoicing(party, missing, await WithholdingsAsync(request, quotation, cancellationToken));
    }

    private static List<string> CustomerMissing(ExternalInvoicingParty party)
    {
        var missing = new List<string>();
        if (party.IsFinalConsumer)
        {
            return missing;
        }

        if (string.IsNullOrWhiteSpace(party.Identification))
        {
            missing.Add(BilledPartyMissingCodes.Identification);
        }

        // Un país vacío es el de la ficha vieja: Colombia, donde la ciudad es el id; fuera de ella, el texto.
        var colombian = string.IsNullOrWhiteSpace(party.Country)
            || string.Equals(party.Country, QuotationPartyDetails.ColombiaCountryCode, StringComparison.OrdinalIgnoreCase);
        if (party.CountryPending)
        {
            missing.Add(BilledPartyMissingCodes.Country);
        }
        else if (colombian ? party.CityId is null : string.IsNullOrWhiteSpace(party.CityName))
        {
            missing.Add(BilledPartyMissingCodes.City);
        }

        return missing;
    }

    // La misma opción y la misma fuente que rigen un pedido (BilledPersonTypeRequired): la fila de facturación por sí sola, o la ficha.
    private async Task<bool> PersonTypeMissingAsync(
        ExternalProjectInvoicingRequest request,
        bool finalConsumer,
        QuotationPartyDetails? billing,
        CancellationToken cancellationToken)
    {
        var source = OrderBilledParty.SourceFor(finalConsumer, billing?.Name);
        if (source == BilledPartySource.FinalConsumer)
        {
            return false;
        }

        var settings = await tenantDirectory.GetRegionalSettingsAsync(new TenantId(request.TenantId), cancellationToken);
        if (settings?.EffectivePersonTypeRequirement != PersonTypeRequirement.OnOrderApproval)
        {
            return false;
        }

        return source == BilledPartySource.BillingParty
            ? billing!.PersonType is null
            : string.IsNullOrWhiteSpace(
                (await customerLookup.FindAsync(request.TenantId, request.CustomerId, cancellationToken))?.PersonType);
    }

    private async Task<IReadOnlyList<ExternalInvoicingWithholding>> WithholdingsAsync(
        ExternalProjectInvoicingRequest request, Quotation? quotation, CancellationToken cancellationToken)
    {
        var account = quotation is null
            ? await CompanyAccountAsync(request, cancellationToken)
            : quotation.BillingAccount;
        IReadOnlyList<WithholdingRate> rates = quotation is not null
            ? [.. quotation.ActiveWithholdings.Select(withholding => withholding.Rate)]
            : await OrderCustomerWithholdings.ResolveAsync(
                withholdingLookup, request.TenantId, request.CustomerId, account, request.Today, cancellationToken);
        if (rates.Count == 0)
        {
            return [];
        }

        // La cotización puede ser de otro año: la unidad tributaria es la de hoy.
        var countries = rates.Where(rate => rate.DependsOnTaxUnit).Select(rate => rate.Country).Distinct().ToList();
        var taxUnits = countries.Count == 0
            ? null
            : await withholdingLookup.TaxUnitsAsync(countries, request.Today, cancellationToken);
        var bases = WithholdingBases.From(request.Lines.Select(line => new LineAmountsView(
            line.Base, 0m, 0m, line.IsService ? ProductKind.Service : ProductKind.Physical)));

        return
        [
            .. ExternalWithholdings
                .Applied(
                    rates,
                    taxUnits,
                    quotation?.BillsToFinalConsumer ?? false,
                    account,
                    request.Currency,
                    quotation is null ? account?.CityId : quotation.OperationCityId,
                    bases)
                .Select(verdict => new ExternalInvoicingWithholding(
                    verdict.Rate.TaxRateId, verdict.Rate.Name, verdict.Rate.Type, verdict.Amount, verdict.Rate.Percentage)),
        ];
    }

    // Lo que un pedido sin cotización congela de la empresa que factura, sin la cuenta: aquí sólo deciden el país y el municipio.
    private async Task<QuotationBillingAccount?> CompanyAccountAsync(
        ExternalProjectInvoicingRequest request, CancellationToken cancellationToken)
    {
        var company = request.CompanyId is { } companyId
            ? await companyLookup.FindAsync(request.TenantId, companyId, cancellationToken)
            : null;
        return company is null
            ? null
            : new QuotationBillingAccount
            {
                CompanyId = company.Id,
                BankName = null,
                AccountNumber = null,
                Currency = request.Currency,
                Country = company.Country,
                CityId = company.CityId,
                ChargesVat = company.ChargesVat,
            };
    }
}
