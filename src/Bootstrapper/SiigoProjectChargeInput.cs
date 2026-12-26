using Modules.Invoicing.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Domain;

namespace Bootstrapper;

/// <summary>
/// La foto de un cobro (<see cref="InvoicingProjectCharge"/>) con la forma que el armador de Siigo ya sabe leer (spec 2026-12-23, tarjetas 676
/// y 731): una línea por tipo de servicio, sin descuento ni flete ni comprobantes; los montos son los del cobro, con el anticipo ya
/// descontado. No vuelve a leer el cobro: sólo consulta la ciudad y el teléfono.
/// </summary>
internal sealed class SiigoProjectChargeInput(SiigoBilledPartyReader billedParty)
{
    public async Task<SiigoInvoiceInput> OfAsync(InvoicingProjectCharge charge, CancellationToken cancellationToken)
    {
        var withheld = charge.Withholdings.Sum(value => value.Amount);
        return new SiigoInvoiceInput(
            charge.ChargeId,
            // El número de pedido sólo sirve a las observaciones, y las de un cobro viajan hechas.
            string.Empty,
            charge.Currency,
            charge.Today,
            CashOnDelivery: false,
            [.. charge.Lines.Select(line => new SiigoInvoiceLineInput(
                line.VariantId, line.Description, 1m, line.Base, 0m, line.TaxPercentage, line.TaxAmount))],
            FreightSubtotal: 0m,
            FreightTaxAmount: 0m,
            FreightTaxPercentage: 0,
            ProductsTotal: charge.Total,
            Total: charge.Total,
            RetentionAmount: withheld,
            NetTotal: charge.Total - withheld,
            [.. charge.Withholdings.Select(value => new SiigoWithholdingInput(
                value.TaxRateId, value.Name, value.Type, value.Amount, value.Percentage))],
            PaymentProofs: [],
            BankAccountKey.Normalize(charge.BankName, charge.AccountNumber),
            BuyerNotes: null,
            await billedParty.ReadAsync(charge.BilledParty, cancellationToken),
            charge.CompanyId,
            charge.Version,
            // El vendedor es el responsable del proyecto: un proyecto en blanco no tiene asesor de cotización.
            charge.ResponsibleMemberId,
            charge.ResponsibleName,
            Observations: charge.Observations);
    }
}
