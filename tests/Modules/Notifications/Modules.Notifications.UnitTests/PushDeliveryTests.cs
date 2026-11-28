using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec WMS 2026-11-28 §4.6: the push delivery's wait for presence (Trello card 6WesunL9).</summary>
public sealed class PushDeliveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);

    private static PushDelivery NewRow() =>
        PushDelivery.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "WmsTaskAssigned", Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), "wms:" + Guid.NewGuid(), Now);

    [Fact]
    public void DeferForPresenceKeepsTheRowPendingUntilTheGivenTime()
    {
        var row = NewRow();
        var until = Now.AddSeconds(45);

        row.DeferForPresence(until);

        Assert.Equal(PushDeliveryStatus.Pending, row.Status);
        Assert.Equal(until, row.ClaimedUntil);
        Assert.Null(row.SkipReason);
        Assert.Null(row.CompletedAt);
    }

    [Fact]
    public void DeferForPresenceNeverGoesBelowZeroAttempts()
    {
        var row = NewRow();

        row.DeferForPresence(Now.AddSeconds(45));

        Assert.Equal(0, row.Attempts);
    }

    [Fact]
    public void AFinishedRowCannotBeDeferred()
    {
        var row = NewRow();
        row.Sent(Now);

        Assert.Throws<InvalidOperationException>(() => row.DeferForPresence(Now.AddSeconds(45)));
    }
}
