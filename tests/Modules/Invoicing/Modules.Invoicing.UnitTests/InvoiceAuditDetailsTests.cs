using System.Text.Json;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 683): el detalle de auditoría de una factura lleva su origen. La de un Cobro de proyecto trae
/// <c>projectChargeId</c>; la de un pedido sale exactamente igual que antes, sin esa clave.</summary>
public sealed class InvoiceAuditDetailsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static string AuditOf(Invoice invoice)
    {
        var publisher = new FakeAuditPublisher(new EventLog());
        InvoiceSupport.Audit(publisher, new FakeExecutionContext(invoice.TenantId), invoice, InvoicingAuditActions.InvoiceCreated, Now);
        return Assert.Single(publisher.Details).Details;
    }

    [Fact]
    public void AnOrderInvoiceAuditKeepsTheShapeItAlwaysHad()
    {
        var order = Guid.CreateVersion7();
        var invoice = Invoice.PendingFor(
            Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceFixtures.Provider, Guid.CreateVersion7(), order, InvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);

        Assert.Equal(
            $$"""{"orderId":"{{order}}","kind":"Order","status":"Pending","number":null,"errorCode":null,"outcome":null,"fromStatus":null}""",
            AuditOf(invoice));
    }

    [Fact]
    public void AProjectChargeInvoiceAuditCarriesTheCharge()
    {
        var charge = Guid.CreateVersion7();
        var invoice = Invoice.PendingForProjectCharge(
            Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceFixtures.Provider, Guid.CreateVersion7(), charge, """{"a":1}""", 7, Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);

        using var details = JsonDocument.Parse(AuditOf(invoice));

        Assert.Equal(charge, details.RootElement.GetProperty("projectChargeId").GetGuid());
        Assert.Equal("ProjectCharge", details.RootElement.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, details.RootElement.GetProperty("orderId").ValueKind);
    }
}
