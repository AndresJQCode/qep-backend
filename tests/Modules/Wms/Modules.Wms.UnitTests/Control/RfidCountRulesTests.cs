using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Control;

/// <summary>Tarjeta 974: qué dice de cada producto el conteo por RFID de una estantería.</summary>
public sealed class RfidCountRulesTests
{
    private static readonly Guid Variant = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Slot = Guid.CreateVersion7();
    private static readonly Guid OtherSlot = Guid.CreateVersion7();

    private static readonly StockKey SlotKey = new(Owner, Slot, Variant, null, StockStatus.Available);

    private static StockOnHand Stock(decimal onHand) => new(SlotKey, onHand);

    private static RfidCountResult Evaluate(
        int tagsRead,
        IReadOnlyList<StockOnHand> balances,
        bool hasTags = true,
        bool isSerial = false,
        decimal? manualQty = null) =>
        RfidCountRules.Evaluate(new RfidCountFacts(Variant, tagsRead, hasTags, isSerial, manualQty, balances));

    [Fact]
    public void AsManyTagsAsStockMatches()
    {
        var result = Evaluate(20, [Stock(20)]);

        Assert.Equal(RfidCountStatus.Matches, result.Status);
        Assert.Null(result.AdjustableKey);
    }

    [Fact]
    public void AShortageInOneSlotDiffersAndNamesItsKey()
    {
        var result = Evaluate(18, [Stock(20)]);

        Assert.Equal(
            new RfidCountResult(Variant, 18, null, 18, 20, RfidCountStatus.Differs, SlotKey), result);
    }

    [Fact]
    public void ASurplusInOneSlotDiffersAndNamesItsKey()
    {
        var result = Evaluate(22, [Stock(20)]);

        Assert.Equal(
            (RfidCountStatus.Differs, 22m, 20m, (StockKey?)SlotKey),
            (result.Status, result.CountedQty, result.ExpectedQty, result.AdjustableKey));
    }

    [Fact]
    public void StockInTwoSlotsAddsUp()
    {
        StockOnHand[] balances = [Stock(12), new(SlotKey with { LocationId = OtherSlot }, 8)];

        Assert.Equal(RfidCountStatus.Matches, Evaluate(20, balances).Status);

        var shortage = Evaluate(18, balances);
        Assert.Equal((RfidCountStatus.Differs, 20m), (shortage.Status, shortage.ExpectedQty));
        Assert.Null(shortage.AdjustableKey);
    }

    [Theory]
    [InlineData("lot")]
    [InlineData("status")]
    [InlineData("owner")]
    [InlineData("handlingUnit")]
    public void TwoLotsTwoStatusesTwoOwnersOrAHandlingUnitHaveNoKey(string what)
    {
        StockOnHand[] balances = what switch
        {
            "lot" => [Stock(10), new(SlotKey with { LotId = Guid.CreateVersion7() }, 10)],
            "status" => [Stock(10), new(SlotKey with { Status = StockStatus.Damaged }, 10)],
            "owner" => [Stock(10), new(SlotKey with { OwnerId = Guid.CreateVersion7() }, 10)],
            _ => [new(SlotKey with { HandlingUnitId = Guid.CreateVersion7() }, 20)],
        };

        var result = Evaluate(18, balances);

        Assert.Equal(RfidCountStatus.Differs, result.Status);
        Assert.Null(result.AdjustableKey);
    }

    [Fact]
    public void AProductWithoutTagsIsUntagged()
    {
        Assert.Equal(RfidCountStatus.Untagged, Evaluate(0, [Stock(5)], hasTags: false).Status);

        var typedShort = Evaluate(0, [Stock(5)], hasTags: false, manualQty: 4);
        Assert.Equal((RfidCountStatus.Differs, (StockKey?)SlotKey), (typedShort.Status, typedShort.AdjustableKey));

        Assert.Equal(RfidCountStatus.Matches, Evaluate(0, [Stock(5)], hasTags: false, manualQty: 5).Status);
    }

    [Fact]
    public void ATaggedProductWithNothingReadDiffers()
    {
        var result = Evaluate(0, [Stock(20)]);

        Assert.Equal((RfidCountStatus.Differs, 0m, (StockKey?)SlotKey), (result.Status, result.CountedQty, result.AdjustableKey));
    }

    [Fact]
    public void AProductWithoutStockIsUnexpected()
    {
        Assert.Equal(RfidCountStatus.Unexpected, Evaluate(1, []).Status);
        Assert.Equal(RfidCountStatus.Unexpected, Evaluate(0, [], manualQty: 3).Status);
        Assert.Equal(RfidCountStatus.Matches, Evaluate(0, [], manualQty: 0).Status);
        Assert.Null(Evaluate(1, []).AdjustableKey);
    }

    // El inventario básico puede dejar una ubicación en negativo: se informa, y no tumba el conteo de la estantería proponiendo sobre él.
    [Fact]
    public void ANegativeBalanceIsReportedWithoutAKey()
    {
        var result = Evaluate(0, [Stock(-3)]);

        Assert.Equal((RfidCountStatus.Differs, -3m), (result.Status, result.ExpectedQty));
        Assert.Null(result.AdjustableKey);
    }

    // «No debería estar aquí» es lo que se leyó y no tiene existencias ahí, aunque después se escriba que hay cero.
    [Fact]
    public void ReadTagsStayUnexpectedEvenWhenZeroIsTyped() =>
        Assert.Equal(RfidCountStatus.Unexpected, Evaluate(1, [], manualQty: 0).Status);

    [Theory]
    [InlineData(18, 20, null)]
    [InlineData(1, 0, null)]
    [InlineData(0, 20, 4)]
    public void ASerialProductIsOnlyReported(int tagsRead, int onHand, int? manualQty)
    {
        var result = Evaluate(tagsRead, onHand == 0 ? [] : [Stock(onHand)], isSerial: true, manualQty: manualQty);

        Assert.Equal(RfidCountStatus.SerialTracked, result.Status);
        Assert.Null(result.AdjustableKey);
    }

    [Fact]
    public void ATypedQuantityReplacesTheTags()
    {
        var result = Evaluate(18, [Stock(20)], manualQty: 20);

        Assert.Equal((RfidCountStatus.Matches, 18, 20m), (result.Status, result.TagsRead, result.CountedQty));
    }

    [Fact]
    public void AFractionalStockNeverMatchesWholeTags() =>
        Assert.Equal(RfidCountStatus.Differs, Evaluate(3, [Stock(2.5m)]).Status);
}
