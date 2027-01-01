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

    private static IReadOnlyList<StockKey> Slots(RfidCountResult result, IReadOnlyList<StockOnHand> balances, Guid? dock = null) =>
        RfidCountRules.SlotsToCount(result, balances, location => location == dock);

    private static IReadOnlyList<StockKey> SlotsOf(
        IReadOnlyList<StockOnHand> balances, Guid? dock = null, int tagsRead = 1) =>
        Slots(Evaluate(tagsRead, balances), balances, dock);

    private static List<StockKey> InKeyOrder(params StockKey[] keys) => [.. keys.Order(StockKeyComparer.Instance)];

    [Fact]
    public void TwoSlotsAskForACountOfEach()
    {
        var other = SlotKey with { LocationId = OtherSlot };
        StockOnHand[] balances = [new(other, 8), Stock(12)];

        Assert.Equal(InKeyOrder(SlotKey, other), SlotsOf(balances, tagsRead: 18));
    }

    [Theory]
    [InlineData("lot")]
    [InlineData("status")]
    [InlineData("owner")]
    public void TwoLotsStatusesOrOwnersInASlotAskForOneCountEach(string what)
    {
        var second = what switch
        {
            "lot" => SlotKey with { LotId = Guid.CreateVersion7() },
            "status" => SlotKey with { Status = StockStatus.Damaged },
            _ => SlotKey with { OwnerId = Guid.CreateVersion7() },
        };

        Assert.Equal(InKeyOrder(SlotKey, second), SlotsOf([Stock(10), new(second, 10)]));
    }

    [Theory]
    [InlineData("oneRow")]
    [InlineData("matches")]
    [InlineData("untagged")]
    [InlineData("serial")]
    [InlineData("unexpected")]
    public void AProductThatIsNotSplitAsksForNoCount(string what)
    {
        StockOnHand[] two = [Stock(12), new(SlotKey with { LocationId = OtherSlot }, 8)];
        StockOnHand[] balances = what switch
        {
            "oneRow" => [Stock(20)],
            "unexpected" => [],
            _ => two,
        };
        var result = what switch
        {
            "matches" => Evaluate(20, balances),
            "untagged" => Evaluate(0, balances, hasTags: false),
            "serial" => Evaluate(18, balances, isSerial: true),
            _ => Evaluate(18, balances),
        };

        Assert.Empty(Slots(result, balances));
    }

    [Fact]
    public void AHandlingUnitTakesItsLocationOut()
    {
        var other = SlotKey with { LocationId = OtherSlot };
        var onPallet = Guid.CreateVersion7();

        Assert.Equal([SlotKey], SlotsOf([Stock(5), new(other with { HandlingUnitId = onPallet }, 5)]));
        Assert.Equal(
            [other],
            SlotsOf([Stock(5), new(SlotKey with { HandlingUnitId = onPallet }, 5), new(other, 3)]));
        Assert.Empty(SlotsOf([new(SlotKey with { HandlingUnitId = onPallet }, 20)]));
    }

    [Fact]
    public void ANegativeSlotIsLeftOut()
    {
        var other = SlotKey with { LocationId = OtherSlot };

        Assert.Equal([other], SlotsOf([Stock(-3), new(other, 5)]));
    }

    [Fact]
    public void AtTheReceivingDockAvailableAndReceivedAreOneCount()
    {
        var received = SlotKey with { Status = StockStatus.Received };
        var other = SlotKey with { LocationId = OtherSlot };

        Assert.Equal([SlotKey], SlotsOf([new(received, 4), Stock(5)], dock: Slot));
        Assert.Equal(InKeyOrder(received, other), SlotsOf([new(received, 4), new(other, 5)], dock: Slot));
        Assert.Equal(InKeyOrder(SlotKey, received), SlotsOf([Stock(5), new(received, 4)]));
    }

    private static readonly DateTimeOffset Today = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    // Ubicaciones en orden: el desempate por StockKeyComparer mira primero la ubicación.
    private static StockKey KeyNumber(int number, Guid? lot = null, StockStatus status = StockStatus.Available) =>
        new(Owner, new Guid(number, 0, 0, new byte[8]), Variant, lot, status);

    private static AskedCount AskedDaysAgo(StockKey key, int days) => new(key, Today.AddDays(-days));

    private static StockKey[] NextOf(
        IReadOnlyList<StockKey> keys, IReadOnlyList<AskedCount> history, int max, Guid? dock = null) =>
        [.. RfidCountRules.NextToCount(keys, history, location => location == dock, max).Order(StockKeyComparer.Instance)];

    [Fact]
    public void WhatWasNeverAskedGoesFirst()
    {
        var next = NextOf([KeyNumber(1), KeyNumber(2), KeyNumber(3)], [AskedDaysAgo(KeyNumber(1), 1)], 2);

        Assert.Equal([KeyNumber(2), KeyNumber(3)], next);
    }

    [Fact]
    public void ThenTheOnesAskedLongestAgo()
    {
        var next = NextOf(
            [KeyNumber(1), KeyNumber(2), KeyNumber(3)],
            [AskedDaysAgo(KeyNumber(1), 1), AskedDaysAgo(KeyNumber(2), 3), AskedDaysAgo(KeyNumber(3), 2)],
            2);

        Assert.Equal([KeyNumber(2), KeyNumber(3)], next);
    }

    [Fact]
    public void SuccessiveCountsReachEverySlot()
    {
        StockKey[] keys = [.. Enumerable.Range(1, 450).Select(number => KeyNumber(number))];
        var asked = new Dictionary<StockKey, DateTimeOffset>();

        for (var round = 0; round < 3; round++)
        {
            var chosen = NextOf(keys, [.. asked.Select(entry => new AskedCount(entry.Key, entry.Value))], 200);
            Assert.Equal(200, chosen.Length);
            foreach (var key in chosen)
            {
                asked[key] = Today.AddMinutes(round);
            }
        }

        Assert.Equal(450, asked.Count);
    }

    [Fact]
    public void ASlotWithoutLotWasAskedIfAnyLotWasCounted()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var withoutLot = KeyNumber(1);
        var never = KeyNumber(2);

        Assert.Equal([never], NextOf([withoutLot, never], [AskedDaysAgo(KeyNumber(1, first), 1)], 1));
        // Con lote sólo mira el suyo: L2 nunca se pidió y gana por el orden de la clave.
        Assert.Equal(
            [KeyNumber(1, second)],
            NextOf([KeyNumber(1, second), never], [AskedDaysAgo(KeyNumber(1, first), 1)], 1));
    }

    [Fact]
    public void AtTheReceivingDockBothStatusesShareTheirHistory()
    {
        var available = KeyNumber(1);
        var never = KeyNumber(2);
        AskedCount[] history = [AskedDaysAgo(KeyNumber(1, status: StockStatus.Received), 1)];

        Assert.Equal([never], NextOf([available, never], history, 1, dock: available.LocationId));
        Assert.Equal([available], NextOf([available, never], history, 1));
    }

    [Fact]
    public void TiesFollowTheStockKeyOrder()
    {
        var next = NextOf([KeyNumber(3), KeyNumber(1), KeyNumber(2)], [], 2);

        Assert.Equal([KeyNumber(1), KeyNumber(2)], next);
    }
}
