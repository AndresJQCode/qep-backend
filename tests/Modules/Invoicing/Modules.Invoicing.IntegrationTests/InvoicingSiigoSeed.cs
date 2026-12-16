using Microsoft.Extensions.DependencyInjection;
using Modules.Siigo.Application;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.IntegrationTests;

internal static class InvoicingSiigoSeed
{
    /// <summary>Deja la conexión configurada para facturar el pedido sembrado, por el repositorio y el dominio de Siigo (el asistente tiene
    /// sus propias pruebas). <c>send_to_dian</c> queda apagado.</summary>
    public static async Task ConfigureSiigoAsync(this InvoicingWorld world, Guid connectionId, PaidOrder order)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var settings = await services.GetRequiredService<ISiigoSettingsRepository>()
            .FindOrCreateAsync(world.TenantId, connectionId, withVariantLinks: true, ct)
            ?? throw new InvalidOperationException("The settings of the connection were not created.");
        settings.UpdateDocument(new SiigoDocumentSettings("24446", "11", "3", false, false, false, "FLETE"));
        settings.ReplaceTaxLinks([new SiigoTaxLink(19, "13156")]);
        settings.UpdatePayments(new SiigoPaymentSettings(
            [new SiigoPaymentLink(BankAccountKey.Normalize(order.Company.BankName, order.Company.AccountNumber)!, "5101")],
            CreditPaymentTypeId: "5102",
            CreditDays: 30,
            CashOnDeliveryPaymentTypeId: "5103",
            DefaultPaymentTypeId: "5101"));
        var seller = await services.GetRequiredService<IMembershipDirectory>()
            .FindActiveMembershipIdAsync(world.OwnerUserId, world.TenantId, ct)
            ?? throw new InvalidOperationException("The owner has no active membership.");
        settings.ReplaceSellerLinks([new SiigoSellerLink(seller, "629", "ANA GOMEZ")]);
        settings.LinkVariant(
            order.VariantId, InvoicingOrderSeed.ProductCode, "p-100", "Aceite esencial Siigo", SiigoLinkOrigin.Manual,
            world.OwnerUserId, DateTimeOffset.UtcNow);
        await services.GetRequiredService<ISiigoUnitOfWork>().SaveChangesAsync(ct);
    }
}
