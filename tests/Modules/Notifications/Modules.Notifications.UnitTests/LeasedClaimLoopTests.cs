using Modules.Notifications.Infrastructure;
using Modules.Tenancy.Application;

namespace Modules.Notifications.UnitTests;

/// <summary>Card 621: the claim loop shared by the leased processors (push, task notice escalation, birthday deliveries).</summary>
public sealed class LeasedClaimLoopTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    private sealed class FakeDeletionState(params Guid[] deleting) : ITenantDeletionState
    {
        public Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(deleting.Contains(tenantId));
    }

    private static LeasedClaimLoop.ClaimedRow Row(Guid tenantId) => new() { Id = Guid.CreateVersion7(), TenantId = tenantId };

    [Fact]
    public async Task EveryLapTakesALeaseCountedFromTheTimeItStarts()
    {
        var deleting = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var elapsed = TimeSpan.Zero;
        var laps = new List<(DateTimeOffset Now, DateTimeOffset LeaseEnd, int Excluded)>();
        var processed = new List<(Guid Id, DateTimeOffset Now, DateTimeOffset LeaseEnd)>();

        var last = await LeasedClaimLoop.RunAsync(
            new FakeDeletionState(deleting),
            batchSize: 2,
            T0,
            () => elapsed,
            Lease,
            (now, leaseEnd, excluded, _) =>
            {
                laps.Add((now, leaseEnd, excluded.Length));
                // The first lap is a full batch of the tenant being deleted and takes five minutes; the second one is what is left.
                IReadOnlyList<LeasedClaimLoop.ClaimedRow> rows = laps.Count == 1 ? [Row(deleting), Row(deleting)] : [Row(other)];
                elapsed = TimeSpan.FromMinutes(5);
                return Task.FromResult(rows);
            },
            (id, now, leaseEnd, _) =>
            {
                processed.Add((id, now, leaseEnd));
                return Task.CompletedTask;
            },
            (_, _) => { },
            () => { },
            CancellationToken.None);

        Assert.Equal(1, last);
        Assert.Equal(2, laps.Count);
        Assert.Equal((T0, T0 + Lease, 0), laps[0]);
        Assert.Equal((T0.AddMinutes(5), T0.AddMinutes(5) + Lease, 1), laps[1]);
        var single = Assert.Single(processed);
        Assert.Equal((T0.AddMinutes(5), T0.AddMinutes(5) + Lease), (single.Now, single.LeaseEnd));
    }

    [Fact]
    public async Task ARowThatThrowsIsReportedAndDoesNotStopTheOthers()
    {
        var tenant = Guid.CreateVersion7();
        var rows = new[] { Row(tenant), Row(tenant) };
        var failed = new List<Guid>();
        var processed = new List<Guid>();
        var cleared = 0;

        var count = await LeasedClaimLoop.RunAsync(
            new FakeDeletionState(),
            batchSize: 20,
            T0,
            () => TimeSpan.Zero,
            Lease,
            (_, _, _, _) => Task.FromResult<IReadOnlyList<LeasedClaimLoop.ClaimedRow>>(rows),
            (id, _, _, _) =>
            {
                processed.Add(id);
                return id == rows[0].Id ? throw new InvalidOperationException("boom") : Task.CompletedTask;
            },
            (id, _) => failed.Add(id),
            () => cleared++,
            CancellationToken.None);

        Assert.Equal(2, count);
        Assert.Equal([rows[0].Id], failed);
        Assert.Equal([rows[0].Id, rows[1].Id], processed);
        Assert.Equal(2, cleared);
    }
}
