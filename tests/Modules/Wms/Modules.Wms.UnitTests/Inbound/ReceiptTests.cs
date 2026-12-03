using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.UnitTests.Inbound;

public sealed class ReceiptTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Variant = Guid.Parse("b0000000-0000-0000-0000-000000000001");
    private static readonly Guid Line = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static ReceiptCountInput Input(
        decimal delta = 1m,
        ReceiptCondition condition = ReceiptCondition.Good,
        IReadOnlyList<Guid>? photos = null,
        string? lotCode = null,
        DateOnly? expiresOn = null) =>
        new(Variant, Line, delta, lotCode, expiresOn, condition, false, photos ?? [], null, "zebra-01", Now);

    private static CountedQuantity Counted(decimal delta, Guid by, ReceiptCountKey? key = null) =>
        new(null, by, key ?? new ReceiptCountKey(Variant, Line, null, null, ReceiptCondition.Good, false), delta, []);

    [Fact]
    public void ConfirmingAndDiscardingBumpTheReceiptVersionAndCountingDoesNot()
    {
        var confirmed = Receipt.Start(Tenant, Guid.NewGuid(), Member, Now);
        Assert.Equal(1, confirmed.Version);
        Assert.Equal(ReceiptStatus.Counting, confirmed.Status);

        ReceiptCount.Record(Tenant, confirmed.Id, Input(), Member, "k-1");
        Assert.Equal(1, confirmed.Version);

        confirmed.Confirm(Member, Now.AddMinutes(1));
        Assert.Equal((ReceiptStatus.Confirmed, 2L), (confirmed.Status, confirmed.Version));
        Assert.Equal((Member, Now.AddMinutes(1)), (confirmed.ConfirmedBy, confirmed.ConfirmedAt));

        var discarded = Receipt.Start(Tenant, Guid.NewGuid(), Member, Now);
        discarded.Discard(Now.AddMinutes(1));
        Assert.Equal((ReceiptStatus.Discarded, 2L), (discarded.Status, discarded.Version));
    }

    [Fact]
    public void AConfirmedReceiptCannotBeDiscarded()
    {
        var receipt = Receipt.Start(Tenant, Guid.NewGuid(), Member, Now);
        receipt.Confirm(Member, Now);

        Assert.Equal(WmsErrorCodes.ReceiptNotCounting, Assert.Throws<WmsDomainException>(() => receipt.Discard(Now)).Code);
        Assert.Equal(WmsErrorCodes.ReceiptNotCounting, Assert.Throws<WmsDomainException>(() => receipt.Confirm(Member, Now)).Code);
    }

    [Fact]
    public void PhotosOnlyTravelWithADamagedCount()
    {
        var one = new[] { Guid.NewGuid() };
        var six = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();

        var good = Assert.Throws<WmsDomainException>(() =>
            ReceiptCount.Record(Tenant, Guid.NewGuid(), Input(condition: ReceiptCondition.Good, photos: one), Member, "k"));
        var tooMany = Assert.Throws<WmsDomainException>(() =>
            ReceiptCount.Record(Tenant, Guid.NewGuid(), Input(condition: ReceiptCondition.Damaged, photos: six), Member, "k"));
        var ok = ReceiptCount.Record(Tenant, Guid.NewGuid(), Input(condition: ReceiptCondition.Damaged, photos: one), Member, "k");

        Assert.Equal(WmsErrorCodes.IncidentEvidenceInvalid, good.Code);
        Assert.Equal(WmsErrorCodes.IncidentEvidenceInvalid, tooMany.Code);
        Assert.Equal(one, ok.PhotoFileIds);
    }

    [Fact]
    public void RecordRejectsAZeroDeltaTrimsTheLotAndKeepsTheCountedAtInUtc()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReceiptCount.Record(Tenant, Guid.NewGuid(), Input(delta: 0m), Member, "k"));

        var local = new DateTimeOffset(2020, 1, 1, 8, 0, 0, TimeSpan.FromHours(-5));
        var input = Input(lotCode: "  L-1  ") with { CountedAt = local };
        var count = ReceiptCount.Record(Tenant, Guid.NewGuid(), input, Member, "k");

        Assert.Equal("L-1", count.LotCode);
        Assert.Equal(TimeSpan.Zero, count.CountedAt.Offset);
        Assert.Equal(local.UtcDateTime, count.CountedAt.UtcDateTime);
        Assert.Equal("k", count.OperationKey);
        Assert.Equal(new ReceiptCountKey(Variant, Line, "L-1", null, ReceiptCondition.Good, false), count.Key);
        Assert.Equal(count.Id, count.ToCounted().CountId);
    }

    [Fact]
    public void TheTallySumsDeltasPerKeyAndTwoOperatorsAdd()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        var sum = ReceiptTally.Sum([Counted(3m, a), Counted(2m, b), Counted(-1m, a)]);

        Assert.Equal(4m, Assert.Single(sum).Value);
    }

    [Fact]
    public void ACorrectionBelowZeroIsRejected()
    {
        var by = Guid.NewGuid();
        var error = Assert.Throws<WmsDomainException>(() => ReceiptTally.EnsureNotNegative([Counted(2m, by)], Counted(-3m, by)));

        Assert.Equal(WmsErrorCodes.ReceiptCountNegative, error.Code);
        ReceiptTally.EnsureNotNegative([Counted(2m, by)], Counted(-2m, by));
    }

    [Fact]
    public void TheSameVariantWithAnotherLotIsAnotherKey()
    {
        var by = Guid.NewGuid();
        var lotA = new ReceiptCountKey(Variant, Line, "A", null, ReceiptCondition.Good, false);
        var lotB = new ReceiptCountKey(Variant, Line, "B", null, ReceiptCondition.Good, false);

        var sum = ReceiptTally.Sum([Counted(1m, by, lotA), Counted(1m, by, lotB)]);

        Assert.Equal(2, sum.Count);
        var error = Assert.Throws<WmsDomainException>(() => ReceiptTally.EnsureNotNegative([Counted(1m, by, lotA)], Counted(-1m, by, lotB)));
        Assert.Equal(WmsErrorCodes.ReceiptCountNegative, error.Code);
    }
}
