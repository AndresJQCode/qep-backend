using System.Text.Json;
using Modules.Purchases.Infrastructure.Persistence;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// <c>purchases.order.wholesale-confirmed.v1</c>: lo que viaja cuando la aprobación del mayorista confirma la orden. La campana
/// lo lee por nombre de campo, así que el nombre y las claves son el contrato.
/// </summary>
public sealed class PurchaseOrderWholesaleConfirmedEventTests
{
    [Fact]
    public void ThePublisherWritesTheConfirmationWithItsContractKeys()
    {
        var order = PurchaseOrderTestData.SentLinkedOrder();
        order.ApplyWholesalerApproval([PurchaseOrderTestData.FinalOf(order.Lines[0], quantity: 1m)], PurchaseOrderTestData.Now);
        using var context = new PurchasesDbContextFactory().CreateDbContext([]);

        new PurchaseOrderEventPublisher(context).PublishWholesaleConfirmed(order, PurchaseOrderTestData.Now);

        var message = Assert.Single(context.Outbox.Local);
        Assert.Equal("purchases.order.wholesale-confirmed.v1", message.EventName);
        Assert.Equal(order.Id.Value.ToString("D"), message.CorrelationId);
        using var document = JsonDocument.Parse(message.PayloadJson);
        var root = document.RootElement;
        Assert.Equal(
            ["createdByMemberId", "occurredAt", "purchaseOrderId", "purchaseOrderNumber", "supplierId", "tenantId", "withChanges"],
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("OC-0007", root.GetProperty("purchaseOrderNumber").GetString());
        Assert.Equal(PurchaseOrderTestData.MemberId, root.GetProperty("createdByMemberId").GetGuid());
        Assert.True(root.GetProperty("withChanges").GetBoolean());
    }
}
