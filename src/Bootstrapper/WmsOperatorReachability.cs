using Bootstrapper.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Notifications.Infrastructure;
using Modules.Notifications.Infrastructure.Persistence;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Spec WMS 2026-11-30 §5.2.4 (R3, D-11): Wms asks whether an operator can be reached now. The hub's member presence answers «connected»
/// (shared with <c>Valkey:Areas:Presence</c>, per pod without it), and <c>notifications.push_devices</c> answers «has a device»: read with
/// raw SQL by column name (<c>tenant_id</c>, <c>member_id</c>; rule <c>sql-entre-modulos</c>) on the Notifications connection, so renaming
/// one compiles and breaks this read. A device only counts with <c>Notifications:Push:Provider = fcm</c>: with <c>off</c> or <c>log</c> no
/// push leaves, so only the connected are reachable.
/// </summary>
internal sealed class WmsOperatorReachability(
    IAppMemberPresence presence,
    NotificationsDbContext notifications,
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
        var withDevice = await notifications.Database
            .SqlQuery<Guid>(
                $"""
                SELECT DISTINCT member_id AS "Value" FROM notifications.push_devices
                WHERE tenant_id = {tenantId} AND member_id = ANY({ids})
                """)
            .ToListAsync(cancellationToken);
        reachable.UnionWith(withDevice);
        return reachable;
    }
}
