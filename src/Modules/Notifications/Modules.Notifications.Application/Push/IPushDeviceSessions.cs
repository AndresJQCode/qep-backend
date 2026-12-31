namespace Modules.Notifications.Application;

/// <summary>Spec 989: the session of the request that registers a device. Notifications does not see Identity.</summary>
public interface IPushRegistrationSession
{
    /// <summary><c>null</c> when the request has no session (the development stub).</summary>
    Guid? SessionId { get; }
}

/// <summary>Spec 989: what a revoked session means for its devices: nothing is sent to them.</summary>
public interface IPushDeviceSessions
{
    /// <summary>The ids of <paramref name="sessionIds"/> that are revoked: all but those whose session exists and has no revocation. An
    /// expired session is not revoked. An empty list answers empty without reading.</summary>
    Task<IReadOnlySet<Guid>> FindRevokedAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken);
}

public static class PushDeviceSessionsExtensions
{
    /// <summary>Spec 989: the one rule of who may still be reached, shared by the send and by Wms: the devices of a revoked session go out,
    /// and one without a known session stays.</summary>
    public static async Task<IReadOnlyList<TDevice>> ExceptRevokedAsync<TDevice>(
        this IPushDeviceSessions sessions,
        IReadOnlyCollection<TDevice> devices,
        Func<TDevice, Guid?> sessionIdOf,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(devices);

        var sessionIds = devices.Select(sessionIdOf).OfType<Guid>().Distinct().ToArray();
        var revoked = await sessions.FindRevokedAsync(sessionIds, cancellationToken);
        return [.. devices.Where(device => sessionIdOf(device) is not { } sessionId || !revoked.Contains(sessionId))];
    }
}
