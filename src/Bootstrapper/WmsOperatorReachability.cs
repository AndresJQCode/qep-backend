using Bootstrapper.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure;
using Modules.Notifications.Infrastructure.Persistence;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Spec WMS 2026-11-30 §5.2.4 (R3, D-11): Wms asks whether an operator can be reached now. The hub's member presence answers «connected»
/// (shared with <c>Valkey:Areas:Presence</c>, per pod without it), and <c>notifications.push_devices</c> answers «has a device», read with
/// EF on the Notifications context, by tenant and members. A device of a revoked session does not count (spec 989,
/// <see cref="IPushDeviceSessions"/>): no push goes to it. A device only counts with <c>Notifications:Push:Provider = fcm</c>: with
/// <c>off</c> or <c>log</c> no push leaves, so only the connected are reachable.
/// </summary>
internal sealed class WmsOperatorReachability(
    IAppMemberPresence presence,
    NotificationsDbContext notifications,
    IPushDeviceSessions deviceSessions,
    IOptions<NotificationsOptions> options) : IWmsOperatorReachability
{
    public async Task<IReadOnlySet<Guid>> FindConnectedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memberIds);

        var connected = new HashSet<Guid>();
        foreach (var member in memberIds.Distinct())
        {
            if (await presence.IsConnectedAsync(tenantId, member, cancellationToken))
            {
                connected.Add(member);
            }
        }

        return connected;
    }

    public async Task<IReadOnlySet<Guid>> FindReachableAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memberIds);

        var reachable = new HashSet<Guid>(await FindConnectedAsync(tenantId, memberIds, cancellationToken));
        if (memberIds.Count == 0
            || !string.Equals(options.Value.Push.Provider, PushOptions.FcmProvider, StringComparison.OrdinalIgnoreCase))
        {
            return reachable;
        }

        var ids = memberIds.Distinct().ToArray();
        var devices = await notifications.PushDevices.AsNoTracking()
            .Where(device => device.TenantId == tenantId && ids.Contains(device.MemberId))
            .Select(device => new { device.MemberId, device.SessionId })
            .ToListAsync(cancellationToken);
        var sessionIds = devices.Where(device => device.SessionId is not null).Select(device => device.SessionId!.Value).Distinct().ToArray();
        var revoked = await deviceSessions.FindRevokedAsync(sessionIds, cancellationToken);
        reachable.UnionWith(devices
            .Where(device => device.SessionId is not { } sessionId || !revoked.Contains(sessionId))
            .Select(device => device.MemberId));
        return reachable;
    }
}
