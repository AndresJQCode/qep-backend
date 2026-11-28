using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Inventory;

/// <summary>Spec 2026-11-28 §1 y §3: una detención nace <c>Stopped</c> y sólo desde ahí se puede reintentar o descartar, una vez.</summary>
public sealed class InventoryEventStopTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static InventoryEventStop NewStop(string? message = "boom") =>
        InventoryEventStop.Stop(
            Guid.CreateVersion7(),
            tenantId: Guid.CreateVersion7(),
            InventoryDocumentTypes.Order,
            documentId: Guid.CreateVersion7(),
            messageId: Guid.CreateVersion7(),
            "quotations.order.created.v1",
            attempts: 10,
            errorType: "System.InvalidOperationException",
            errorMessage: message,
            Now);

    [Fact]
    public void ANewStopIsStoppedWithoutResolution()
    {
        var stop = NewStop();

        Assert.Equal(InventoryEventStopStatus.Stopped, stop.Status);
        Assert.Equal(10, stop.Attempts);
        Assert.Null(stop.ResolvedAt);
        Assert.Null(stop.ResolvedByMemberId);
        Assert.Null(stop.ResolutionReason);
    }

    [Fact]
    public void TheErrorMessageIsCutAtOneThousandCharacters()
    {
        var stop = NewStop(new string('x', 5000));

        Assert.Equal(InventoryEventStop.ErrorMessageMaxLength, stop.ErrorMessage.Length);
        Assert.Equal(1000, InventoryEventStop.ErrorMessageMaxLength);
    }

    [Fact]
    public void RetryRecordsWhoAndWhen()
    {
        var stop = NewStop();
        var member = Guid.CreateVersion7();

        stop.MarkRetried(member, Now.AddMinutes(3));

        Assert.Equal(InventoryEventStopStatus.Retried, stop.Status);
        Assert.Equal(member, stop.ResolvedByMemberId);
        Assert.Equal(Now.AddMinutes(3), stop.ResolvedAt);
        Assert.Null(stop.ResolutionReason);
    }

    [Fact]
    public void DiscardRecordsWhoWhenAndWhy()
    {
        var stop = NewStop();
        var member = Guid.CreateVersion7();

        stop.MarkDiscarded(member, "  The warehouse was closed on purpose.  ", Now.AddMinutes(3));

        Assert.Equal(InventoryEventStopStatus.Discarded, stop.Status);
        Assert.Equal(member, stop.ResolvedByMemberId);
        Assert.Equal("The warehouse was closed on purpose.", stop.ResolutionReason);
    }

    [Fact]
    public void AResolvedStopCannotBeRetriedOrDiscardedAgain()
    {
        var retried = NewStop();
        retried.MarkRetried(Guid.CreateVersion7(), Now);
        var discarded = NewStop();
        discarded.MarkDiscarded(Guid.CreateVersion7(), "reason", Now);

        foreach (var stop in new[] { retried, discarded })
        {
            var retry = Assert.Throws<WmsDomainException>(() => stop.MarkRetried(Guid.CreateVersion7(), Now));
            var discard = Assert.Throws<WmsDomainException>(() => stop.MarkDiscarded(Guid.CreateVersion7(), "again", Now));
            Assert.Equal("wms.inventory_event_stop.not_stopped", retry.Code);
            Assert.Equal("wms.inventory_event_stop.not_stopped", discard.Code);
        }
    }

    [Fact]
    public void ADiscardNeedsAReasonOfAtMostFiveHundredCharacters()
    {
        Assert.Equal(500, InventoryEventStop.ReasonMaxLength);
        foreach (var reason in new[] { "", "   ", new string('x', 501) })
        {
            var stop = NewStop();
            var error = Assert.Throws<WmsDomainException>(() => stop.MarkDiscarded(Guid.CreateVersion7(), reason, Now));
            Assert.Equal("wms.inventory_event_stop.reason_invalid", error.Code);
            Assert.Equal(InventoryEventStopStatus.Stopped, stop.Status);
        }
    }
}
