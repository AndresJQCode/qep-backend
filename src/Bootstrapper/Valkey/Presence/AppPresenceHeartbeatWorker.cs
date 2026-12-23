using Bootstrapper.Realtime;
using BuildingBlocks.Application;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Bootstrapper.Valkey.Presence;

/// <summary>
/// The heartbeat of the app hub's member presence (spec 2026-11-22 D-1), calqued on <see cref="PresenceHeartbeatWorker"/>: every 30 s it
/// takes this pod's snapshot of connected members and, in one batch, rewrites each tenant's <c>qep:rt:online:{tenantId}</c> entries with
/// the current time, renews the <c>EXPIRE</c> and trims whoever did not beat inside the window. It brings back a member another pod
/// removed while they are still here, and fixes a write of <see cref="ValkeyAppMemberPresence"/> that was lost. Only registered with
/// <c>Valkey:Areas:Presence</c> on.
///
/// Spec 2026-12-07 §2.3: in the same batch it renews, per member of <see cref="AppHubConnections.ActiveSnapshot"/>, the activity mark of
/// each connection that is not hidden in <c>qep:rt:active:{tenantId}:{memberId}</c>, and trims what is older than the inactivity threshold.
/// A hidden connection is not renewed: it was removed when it reported.
/// </summary>
internal sealed partial class AppPresenceHeartbeatWorker(
    AppHubConnections connections,
    ValkeyGateway gateway,
    TimeProvider time,
    IOptions<AppPresenceOptions> options,
    ILogger<AppPresenceHeartbeatWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The app presence heartbeat failed; it runs again on the next interval.")]
    private static partial void LogBeatFailed(ILogger logger, Exception exception);

    // Card 594: the loop is the shared one (PeriodicLoop), driven by the same TimeProvider. A failure that escapes the gateway is logged
    // and the next beat runs, instead of leaving ExecuteAsync.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterInterval(nameof(AppPresenceHeartbeatWorker), ValkeyPresence.HeartbeatInterval),
            BeatAsync,
            exception => LogBeatFailed(logger, exception),
            stoppingToken,
            time);

    /// <summary>One beat, internal for the tests so no loop gets in the way. A failure is counted by the gateway.</summary>
    internal async Task BeatAsync(CancellationToken cancellationToken)
    {
        var snapshot = connections.Snapshot();
        if (snapshot.Count == 0)
        {
            return;
        }

        var active = connections.ActiveSnapshot();

        var now = time.GetUtcNow();
        var score = ValkeyPresence.ScoreOf(now);
        var cutoff = ValkeyPresence.CutoffOf(now);
        var activeCutoff = (now - options.Value.GetInactivityThreshold()).ToUnixTimeSeconds();
        await gateway.TryAsync(
            ValkeyArea.Presence,
            async database =>
            {
                var batch = database.CreateBatch();
                var pending = new List<Task>(snapshot.Count * 3);
                foreach (var (tenantId, memberIds) in snapshot)
                {
                    var key = ValkeyKeys.AppOnline(tenantId);
                    var entries = memberIds.Select(memberId => new SortedSetEntry(memberId.ToString("D"), score)).ToArray();
                    pending.Add(batch.SortedSetAddAsync(key, entries));
                    pending.Add(batch.KeyExpireAsync(key, ValkeyPresence.KeyTtl));
                    pending.Add(batch.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, cutoff, Exclude.Stop));
                }

                foreach (var (tenantId, entries) in active)
                {
                    foreach (var byMember in entries.GroupBy(entry => entry.MemberId))
                    {
                        var key = ValkeyKeys.AppActive(tenantId, byMember.Key);
                        var marks = byMember.Select(entry => new SortedSetEntry(entry.ConnectionId, score)).ToArray();
                        pending.Add(batch.SortedSetAddAsync(key, marks));
                        pending.Add(batch.KeyExpireAsync(key, ValkeyPresence.KeyTtl));
                        pending.Add(batch.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, activeCutoff, Exclude.Stop));
                    }
                }

                batch.Execute();
                await Task.WhenAll(pending).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }
}
