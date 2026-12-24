using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Domain;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="ISiigoProjectChargeSource"/> (spec 2026-12-23, tarjeta 676): el cobro con la forma que el armador ya sabe leer.
/// Una línea por tipo de servicio, sin descuento ni flete ni comprobantes; los montos son los del cobro, con el anticipo ya descontado.
/// </summary>
internal sealed class SiigoProjectChargeSource(ProjectChargeInvoiceSource source, SiigoBilledPartyReader billedParty)
    : ISiigoProjectChargeSource
{
    public async Task<SiigoInvoiceInput> GetAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        var (facts, external) = await source.GetAsync(tenantId, projectId, chargeId, cancellationToken);
        var total = facts.Amounts.Total;
        var withheld = external.Withholdings.Sum(value => value.Amount);
        return new SiigoInvoiceInput(
            facts.ChargeId,
            // El número de pedido sólo sirve a las observaciones, y las de un cobro viajan hechas.
            string.Empty,
            facts.Currency,
            facts.Today,
            CashOnDelivery: false,
            [.. facts.Lines.Select(line => new SiigoInvoiceLineInput(
                line.Service.VariantId, $"{facts.Concept} ({line.Service.Name})", 1m, line.Base, 0m, line.Service.TaxPercentage,
                line.TaxAmount))],
            FreightSubtotal: 0m,
            FreightTaxAmount: 0m,
            FreightTaxPercentage: 0,
            ProductsTotal: total,
            Total: total,
            RetentionAmount: withheld,
            NetTotal: total - withheld,
            [.. external.Withholdings.Select(value => new SiigoWithholdingInput(
                value.TaxRateId, value.Name, value.Type, value.Amount, value.Percentage))],
            PaymentProofs: [],
            BankAccountKey.Normalize(facts.Account?.BankName, facts.Account?.AccountNumber),
            BuyerNotes: null,
            await billedParty.ReadAsync(InvoicingBilledParties.Of(external.BilledParty), cancellationToken),
            facts.CompanyId,
            facts.Version,
            // El vendedor es el responsable del proyecto: un proyecto en blanco no tiene asesor de cotización.
            facts.ResponsibleMemberId,
            facts.ResponsibleName,
            Observations: facts.Observations);
    }
}
