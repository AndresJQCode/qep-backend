using Bootstrapper.Realtime;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Bootstrapper.Valkey.Presence;

/// <summary>
/// The <see cref="IAppMemberPresence"/> with <c>Valkey:Areas:Presence</c> on (spec 2026-11-22 D-1): every change goes at once to
/// <c>qep:rt:online:{tenantId}</c> so another pod's worker sees the member without waiting for a heartbeat, and
/// <see cref="AppPresenceHeartbeatWorker"/> keeps it alive. Writes are not awaited: the hub never hangs on Valkey, and a lost write is
/// corrected by the next heartbeat. Closing a tab removes the member only when this pod has no other tab of them; if another pod still
/// has one, that pod's heartbeat puts them back. A read that fails answers from this pod's registry, which can only say «connected» for
/// the pod's own members; the worker treats the rest as disconnected and escalates, which is the safe side.
///
/// Spec 2026-12-07 §2.3: besides that, <c>qep:rt:active:{tenantId}:{memberId}</c> has one entry per connection (its id), scored by its
/// activity mark. <see cref="IsActiveAsync"/> is a single <c>ZCOUNT</c> over the marks newer than the inactivity threshold. A connection
/// enters on connect and on <c>ReportVisibility(true)</c>, leaves on <c>ReportVisibility(false)</c> and on disconnect, and the heartbeat
/// renews the ones this pod still holds visible. <c>Connected</c>/<c>Disconnected</c> are not awaited; the visibility report is, so two
/// reports in a row cannot be reordered.
/// </summary>
internal sealed class ValkeyAppMemberPresence(
    LocalAppMemberPresence local,
    AppHubConnections connections,
    ValkeyGateway gateway,
    TimeProvider time,
    IOptions<AppPresenceOptions> options) : IAppMemberPresence
{
    public void Connected(Guid tenantId, Guid memberId, string connectionId)
    {
        // Sent before the online write returns and before any invocation of this connection can run (TryAsync calls the delegate in line).
        MarkActive(tenantId, memberId, connectionId);
        var key = ValkeyKeys.AppOnline(tenantId);
        var score = ValkeyPresence.ScoreOf(time.GetUtcNow());
        _ = gateway.TryAsync(
            ValkeyArea.Presence,
            async database =>
            {
                var add = database.SortedSetAddAsync(key, memberId.ToString("D"), score);
                var expire = database.KeyExpireAsync(key, ValkeyPresence.KeyTtl);
                await Task.WhenAll(add, expire).ConfigureAwait(false);
                return true;
            },
            CancellationToken.None);
    }

    public void Disconnected(Guid tenantId, Guid memberId, string connectionId)
    {
        // The entry belongs to this connection alone: it goes whether or not the member has other tabs.
        var activeKey = ValkeyKeys.AppActive(tenantId, memberId);
        _ = gateway.TryAsync(
            ValkeyArea.Presence,
            database => database.SortedSetRemoveAsync(activeKey, connectionId),
            CancellationToken.None);

        if (connections.HasMember(tenantId, memberId))
        {
            return;
        }

        var key = ValkeyKeys.AppOnline(tenantId);
        _ = gateway.TryAsync(
            ValkeyArea.Presence,
            database => database.SortedSetRemoveAsync(key, memberId.ToString("D")),
            CancellationToken.None);
    }

    public async Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var key = ValkeyKeys.AppOnline(tenantId);
        var cutoff = ValkeyPresence.CutoffOf(time.GetUtcNow());
        var attempt = await gateway.TryAsync(
            ValkeyArea.Presence,
            database => database.SortedSetScoreAsync(key, memberId.ToString("D")),
            cancellationToken).ConfigureAwait(false);

        return attempt.Succeeded
            ? attempt.Value is { } score && score > cutoff
            : await local.IsConnectedAsync(tenantId, memberId, cancellationToken).ConfigureAwait(false);
    }

    public async Task VisibilityChangedAsync(
        Guid tenantId, Guid memberId, string connectionId, bool visible, CancellationToken cancellationToken)
    {
        if (visible)
        {
            await MarkActive(tenantId, memberId, connectionId).ConfigureAwait(false);
            return;
        }

        var key = ValkeyKeys.AppActive(tenantId, memberId);
        await gateway.TryAsync(
            ValkeyArea.Presence,
            database => database.SortedSetRemoveAsync(key, connectionId),
            cancellationToken).ConfigureAwait(false);
    }

    private Task<ValkeyAttempt<bool>> MarkActive(Guid tenantId, Guid memberId, string connectionId)
    {
        var key = ValkeyKeys.AppActive(tenantId, memberId);
        var score = ValkeyPresence.ScoreOf(time.GetUtcNow());
        return gateway.TryAsync(
            ValkeyArea.Presence,
            async database =>
            {
                var add = database.SortedSetAddAsync(key, connectionId, score);
                var expire = database.KeyExpireAsync(key, ValkeyPresence.KeyTtl);
                await Task.WhenAll(add, expire).ConfigureAwait(false);
                return true;
            },
            CancellationToken.None);
    }

    public async Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var key = ValkeyKeys.AppActive(tenantId, memberId);
        var cutoff = (time.GetUtcNow() - options.Value.GetInactivityThreshold()).ToUnixTimeSeconds();
        var attempt = await gateway.TryAsync(
            ValkeyArea.Presence,
            database => database.SortedSetLengthAsync(key, cutoff, double.PositiveInfinity, Exclude.Start),
            cancellationToken).ConfigureAwait(false);

        return attempt.Succeeded
            ? attempt.Value > 0
            : await local.IsActiveAsync(tenantId, memberId, cancellationToken).ConfigureAwait(false);
    }
}
