using Modules.Quotations.Application;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Domain;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="ISiigoOrderSource"/> (spec 2026-11-18 §5.5) sobre <see cref="IExternalOrderInvoicing"/> de Quotations. Vive
/// en Bootstrapper porque Siigo no referencia a Quotations (<c>SiigoLayerTests</c>): traduce los enums de documento y de persona <b>por
/// nombre</b> (<c>SiigoOrderSourceParityTests</c> amarra los dos juegos)
/// y la cuenta de cobro a la clave con que Siigo vincula la forma de pago (<see cref="BankAccountKey"/>). La parte facturada la arma
/// <see cref="SiigoBilledPartyReader"/>.
/// </summary>
internal sealed class SiigoOrderSource(IExternalOrderInvoicing invoicing, SiigoBilledPartyReader billedParty)
    : ISiigoOrderSource
{
    public async Task<SiigoInvoiceInput?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        var order = await invoicing.GetForInvoicingAsync(tenantId, orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var party = await billedParty.ReadAsync(InvoicingBilledParties.Of(order.BilledParty), cancellationToken);
        return new SiigoInvoiceInput(
            order.OrderId,
            order.OrderNumber,
            order.Currency,
            order.Today,
            order.CashOnDelivery,
            [.. order.Lines.Select(line => new SiigoInvoiceLineInput(
                line.VariantId, line.Name, line.Quantity, line.Subtotal, line.DiscountPercentage, line.TaxPercentage, line.TaxAmount,
                line.IsGift, line.ListUnitPrice))],
            order.FreightSubtotal,
            order.FreightTaxAmount,
            order.FreightTaxPercentage,
            order.ProductsTotal,
            order.Total,
            order.RetentionAmount,
            order.NetTotal,
            [.. order.Withholdings.Select(value => new SiigoWithholdingInput(value.TaxRateId, value.Name, value.Type, value.Amount, value.Percentage))],
            [.. order.PaymentProofs.Select(proof => new SiigoPaymentProofInput(proof.ProofId, proof.Amount))],
            BankAccountKey.Normalize(order.BillingAccountBankName, order.BillingAccountNumber),
            order.BuyerNotes,
            party,
            order.CompanyId,
            order.Version,
            order.AdvisorMembershipId,
            order.AdvisorLabel,
            order.ShippingAddress,
            order.ShippingCity);
    }
}
