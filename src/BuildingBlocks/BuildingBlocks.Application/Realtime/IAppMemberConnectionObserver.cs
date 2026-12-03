namespace BuildingBlocks.Application.Realtime;

/// <summary>
/// Spec WMS 2026-11-30 §6.1 (R3, D-11): a module that needs to know when a member opens or closes QEP, without polling and without an HTTP
/// heartbeat. The global hub calls every registered observer right where it registers the member's presence: on every new connection, and
/// when this pod closes the member's last connection. The keep-alive is a WebSocket frame, so a closed app is known without asking.
/// <para>Each call runs in its own <c>try</c> in the hub: an observer that throws or is slow never refuses or drops a connection. Keep it to
/// one write. A disconnect another pod still holds is not reported here; whoever needs certainty asks the presence later.</para>
/// </summary>
public interface IAppMemberConnectionObserver
{
    Task OnConnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken);

    Task OnDisconnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken);
}
