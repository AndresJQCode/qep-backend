using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Domain;
using Fixtures = Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>Tarjeta 941: el pedido mayorista guarda lo que pidió el distribuidor y, con ello, por qué cambió o quitó cada
/// línea. «Ajustada» no se guarda: sale de comparar lo pedido con las líneas de hoy.</summary>
public sealed class OrderRequestedLinesTests
{
    private static readonly Guid A = Guid.CreateVersion7();
    private static readonly Guid B = Guid.CreateVersion7();
    private static readonly Guid C = Guid.CreateVersion7();
    private static readonly Guid SourceA = Guid.CreateVersion7();
    private static readonly Guid SourceB = Guid.CreateVersion7();
    private static readonly Guid SourceC = Guid.CreateVersion7();
    private static readonly MemberId Advisor = Fixtures.Advisor;
    private static readonly DateTimeOffset Now = Fixtures.Now;

    private static Order NewOrder() => Fixtures.Wholesale(
        Fixtures.Line(A, 10m, 11_900m, SourceA),
        Fixtures.Line(B, 5m, 8_000m, SourceB));

    private static OrderItem Item(Order order, Guid variantId) => order.Items.Single(item => item.VariantId == variantId);

    private static void SetQuantity(Order order, Guid variantId, decimal quantity) =>
        order.UpdateItemQuantity(Item(order, variantId).Id, quantity, 0m, 0, Advisor, Now);

    private static void SetPrice(Order order, Guid variantId, decimal unitPrice) =>
        order.ChangeItemUnitPrice(Item(order, variantId).Id, unitPrice, Advisor, Now);

    private static void Remove(Order order, Guid variantId) =>
        order.RemoveItem(Item(order, variantId).Id, Advisor, Now);

    private static void Add(Order order, Guid variantId, decimal quantity, decimal unitPrice) =>
        order.AddItem(
            OrderItemId.New(), variantId, variantId, quantity, unitPrice, 0m, 0, OrderLineCosts.None, Advisor, Now);

    private static IReadOnlyList<OrderChangeReasonEdit> SetReasons(Order order, params (Guid VariantId, string? Reason)[] reasons) =>
        order.SetChangeReasons(reasons.ToDictionary(pair => pair.VariantId, pair => pair.Reason), Advisor, Now);

    [Fact]
    public void AWholesaleOrderRemembersWhatTheDistributorRequested()
    {
        var order = NewOrder();

        Assert.Equal(
            [(A, SourceA, "Aceite", 10m, 11_900m, (string?)null), (B, SourceB, "Aceite", 5m, 8_000m, (string?)null)],
            order.RequestedLines
                .OrderBy(line => line.Position)
                .Select(line => (line.VariantId, line.SourcePurchaseOrderLineId, line.ProductName, line.Quantity, line.UnitPrice, line.ChangeReason)));
        Assert.Empty(order.WholesaleAdjustments);
        Assert.Empty(Fixtures.Manual(Fixtures.Line(A, 1m, 1_000m)).RequestedLines);
    }

    [Fact]
    public void AChangedQuantityAChangedPriceAndARemovedLineAreAdjustments()
    {
        var order = Fixtures.Wholesale(
            Fixtures.Line(A, 10m, 11_900m, SourceA),
            Fixtures.Line(B, 5m, 8_000m, SourceB),
            Fixtures.Line(C, 2m, 3_000m, SourceC));

        SetQuantity(order, A, 6m);
        SetPrice(order, B, 7_500m);
        Remove(order, C);

        Assert.Equal(
            [
                new OrderWholesaleAdjustment(A, SourceA, "Aceite", 10m, null, false),
                new OrderWholesaleAdjustment(B, SourceB, "Aceite", 5m, null, false),
                new OrderWholesaleAdjustment(C, SourceC, "Aceite", 2m, null, true),
            ],
            order.WholesaleAdjustments);
    }

    [Fact]
    public void TheReasonAndTheRequestedQuantitySurviveSeveralEdits()
    {
        var order = NewOrder();
        SetQuantity(order, A, 6m);
        SetReasons(order, (A, "Sin existencias"));

        SetQuantity(order, A, 4m);
        order.DropSettledChangeReasons();

        var adjustment = Assert.Single(order.WholesaleAdjustments);
        Assert.Equal((10m, "Sin existencias"), (adjustment.RequestedQuantity, adjustment.ChangeReason));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALineBackToWhatWasRequestedLosesItsReason(bool byQuantity)
    {
        var order = NewOrder();
        Change(order, byQuantity, changed: true);
        SetReasons(order, (A, "Sin existencias"));

        Change(order, byQuantity, changed: false);
        order.DropSettledChangeReasons();
        Change(order, byQuantity, changed: true);

        Assert.Null(Assert.Single(order.WholesaleAdjustments).ChangeReason);

        static void Change(Order order, bool byQuantity, bool changed)
        {
            if (byQuantity)
            {
                SetQuantity(order, A, changed ? 6m : 10m);
            }
            else
            {
                SetPrice(order, A, changed ? 11_000m : 11_900m);
            }
        }
    }

    [Theory]
    [InlineData("  Sin existencias  ", "Sin existencias")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void TheReasonIsTrimmedAndBlankMeansNone(string? input, string? expected)
    {
        var order = NewOrder();
        SetQuantity(order, A, 6m);

        SetReasons(order, (A, input));

        Assert.Equal(expected, Assert.Single(order.WholesaleAdjustments).ChangeReason);
    }

    [Fact]
    public void AReasonOverTwoHundredCharactersIsRejected()
    {
        var order = NewOrder();
        SetQuantity(order, A, 6m);
        SetQuantity(order, B, 4m);
        var version = order.Version;

        var error = Assert.Throws<QuotationsDomainException>(() =>
            SetReasons(order, (A, "Sin existencias"), (B, new string('x', 201))));

        Assert.Equal(WholesaleOrderErrors.ChangeReasonTooLong, error.Code);
        Assert.Equal(version, order.Version);
        Assert.All(order.WholesaleAdjustments, adjustment => Assert.Null(adjustment.ChangeReason));

        SetReasons(order, (A, "  " + new string('x', 200) + "  "));

        Assert.Equal(new string('x', 200), order.WholesaleAdjustments[0].ChangeReason);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("added")]
    [InlineData("foreign")]
    public void AReasonForALineThatIsNotAnAdjustmentIsIgnored(string kind)
    {
        var order = NewOrder();
        Add(order, C, 1m, 2_000m);
        var variantId = kind switch { "unchanged" => A, "added" => C, _ => Guid.CreateVersion7() };
        var version = order.Version;

        var changes = SetReasons(order, (variantId, "Motivo"));

        Assert.Empty(changes);
        Assert.Equal(version, order.Version);
        Assert.All(order.RequestedLines, line => Assert.Null(line.ChangeReason));
    }

    [Fact]
    public void AnAdjustmentMissingFromTheListLosesItsReason()
    {
        var order = NewOrder();
        SetQuantity(order, A, 6m);
        SetQuantity(order, B, 4m);
        SetReasons(order, (A, "Uno"), (B, "Dos"));

        var changes = SetReasons(order, (A, "Uno"));

        Assert.Equal(new OrderChangeReasonEdit("Aceite", null), Assert.Single(changes));
        Assert.Equal([(A, "Uno"), (B, null)], order.WholesaleAdjustments.Select(value => (value.VariantId, value.ChangeReason)));
    }

    [Fact]
    public void ChangingReasonsRaisesTheVersionOnce()
    {
        var order = NewOrder();
        SetQuantity(order, A, 6m);
        SetQuantity(order, B, 4m);
        var version = order.Version;

        SetReasons(order, (A, "Uno"), (B, "Dos"));

        Assert.Equal(version + 1, order.Version);

        Assert.Empty(SetReasons(order, (A, "Uno"), (B, "Dos")));

        Assert.Equal(version + 1, order.Version);
    }

    [Fact]
    public void ARemovedLineAddedAgainKeepsItsPurchaseOrderLine()
    {
        var order = NewOrder();
        Remove(order, B);

        Add(order, B, 5m, 8_000m);

        Assert.Equal(SourceB, Item(order, B).SourcePurchaseOrderLineId);
        Assert.Empty(order.WholesaleAdjustments);

        Remove(order, B);
        Add(order, B, 5m, 8_500m);

        var adjustment = Assert.Single(order.WholesaleAdjustments);
        Assert.Equal((B, false), (adjustment.VariantId, adjustment.Removed));
    }

    [Fact]
    public void ANewRoundingRuleDoesNotTurnUntouchedLinesIntoAdjustments()
    {
        var order = Order.CreateFromWholesale(
            OrderId.New(),
            Fixtures.TenantId,
            "PED-2026-0044",
            new OrderHeader(Fixtures.ClientId, Advisor, "USD", null, IsRetail: false, null, false, []),
            QuotationParties.Empty,
            Fixtures.Account with { Currency = "USD" },
            [Fixtures.Line(A, 1m, 10.40m, SourceA)],
            null,
            Advisor,
            Now,
            DateOnly.FromDateTime(Now.UtcDateTime),
            Fixtures.BuyerTenantId,
            Fixtures.PurchaseOrderId,
            Fixtures.PurchaseOrderNumber);

        order.UsePriceRounding(new PriceRounding(0, PriceRoundingMode.Nearest), Now);

        Assert.Equal(10m, Item(order, A).UnitPrice);
        Assert.Empty(order.WholesaleAdjustments);
    }

    [Fact]
    public void AnApprovedOrderKeepsItsReasonsAndRejectsNewOnes()
    {
        var order = NewOrder();
        SetQuantity(order, A, 6m);
        SetReasons(order, (A, "Sin existencias"));
        order.ApproveWholesale(Advisor, Now);

        var error = Assert.Throws<QuotationsDomainException>(() => SetReasons(order, (A, "Otro")));

        Assert.Equal(ExternalOrderErrors.NotEditable, error.Code);
        Assert.Equal("Sin existencias", Assert.Single(order.WholesaleAdjustments).ChangeReason);
    }

    [Fact]
    public void ReasonsOnAManualOrderAreRejected()
    {
        var order = Fixtures.Manual(Fixtures.Line(A, 1m, 1_000m));

        var error = Assert.Throws<QuotationsDomainException>(() => SetReasons(order, (A, "Motivo")));

        Assert.Equal(WholesaleOrderErrors.SourceInvalid, error.Code);
    }
}
