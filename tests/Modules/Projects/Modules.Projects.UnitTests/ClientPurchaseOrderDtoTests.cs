using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary><c>invoiced</c> y <c>balance</c> (tarjeta 664): antes de IVA y en la moneda de la orden. Los esperados son los literales de la mesa
/// 15 del prototipo.</summary>
public sealed class ClientPurchaseOrderDtoTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 23);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    private static ClientPurchaseOrder Order(decimal? amount, string currency = "COP") => ClientPurchaseOrder.Create(
        Tenant, ProjectId, new ClientPurchaseOrderData("OC-1", Today, amount, currency, null, Guid.CreateVersion7(), "oc.pdf", []), Now);

    private static ProjectCharge Charge(ClientPurchaseOrder order, long number, decimal @base, decimal tax, string currency, bool invoiced, bool paid)
    {
        var charge = ProjectCharge.Mark(
            Tenant, ProjectId, number, ProjectChargeKind.Milestone, "Hito", currency, new ProjectChargeAmounts(@base, @base, 0m, tax),
            Guid.CreateVersion7(), null, Now);
        charge.SetPurchaseOrder(order.Id, currentInForce: false, Now);
        if (invoiced)
        {
            charge.SetInvoice("FV-1", Today, Guid.CreateVersion7(), InvoiceGates.Of(), Now);
        }

        if (paid)
        {
            charge.SetPayment(Today, null, Today, Now);
        }

        return charge;
    }

    private static IReadOnlyList<ProjectCharge> PaidAdvanceAndConfirmedDelivery(ClientPurchaseOrder order) =>
    [
        Charge(order, 1, 27_200_000m, 532_000m, "COP", invoiced: true, paid: true),
        Charge(order, 2, 20_400_000m, 0m, "COP", invoiced: false, paid: false),
    ];

    [Fact]
    public void TheBalanceIsWhatIsLeftBeforeVat()
    {
        var order = Order(47_600_000m);

        var dto = ClientPurchaseOrderDto.Of(order, PaidAdvanceAndConfirmedDelivery(order));

        Assert.Equal((27_200_000m, (decimal?)20_400_000m), (dto.Invoiced, dto.Balance));
        Assert.Equal(2, dto.ChargeIds.Count);
    }

    [Fact]
    public void TheBalanceCanBeNegative()
    {
        var order = Order(20_000_000m);

        Assert.Equal(-7_200_000m, ClientPurchaseOrderDto.Of(order, PaidAdvanceAndConfirmedDelivery(order)).Balance);
    }

    [Fact]
    public void WithoutAnAmountThereIsNoBalance()
    {
        var order = Order(null);

        Assert.Null(ClientPurchaseOrderDto.Of(order, PaidAdvanceAndConfirmedDelivery(order)).Balance);
    }

    [Fact]
    public void AChargeInAnotherCurrencyIsNotAdded()
    {
        var order = Order(1_000m, "USD");

        var dto = ClientPurchaseOrderDto.Of(order, [Charge(order, 1, 500m, 0m, "COP", invoiced: true, paid: false)]);

        Assert.Equal((0m, (decimal?)1_000m), (dto.Invoiced, dto.Balance));
    }
}
