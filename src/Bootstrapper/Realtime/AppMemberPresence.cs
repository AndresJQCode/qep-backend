namespace Bootstrapper.Realtime;

/// <summary>
/// Spec 2026-11-22 D-1 and §5.4: whether a member has QEP open, fed by the app hub, which every member with a tenant opens. It decides if
/// a task notice still has to be sent: someone looking at the bell does not need a WhatsApp. Calqued on the inbox presence
/// (<c>MessagingPresence</c>), but keyed by member and tenant instead of by connection, because the question is «is anyone of this member
/// there?».
/// </summary>
internal interface IAppMemberPresence
{
    /// <summary>The hub registered a connection of this member (already in <see cref="AppHubConnections"/>). Never throws, never waits.</summary>
    void Connected(Guid tenantId, Guid memberId, string connectionId);

    /// <summary>The hub removed a connection of this member from <see cref="AppHubConnections"/>; other tabs may remain.</summary>
    void Disconnected(Guid tenantId, Guid memberId, string connectionId);

    /// <summary>Spec 2026-12-07 §2.2: the connection went hidden (<paramref name="visible"/> false) or visible again. The hub calls it only when
    /// the state changed, and waits for it so two reports in a row are written in order. The registry (<see cref="AppHubConnections"/>) is
    /// already updated.</summary>
    Task VisibilityChangedAsync(Guid tenantId, Guid memberId, string connectionId, bool visible, CancellationToken cancellationToken);

    /// <summary>Whether the member has QEP open in any connection, visible or not. WMS and the task notice escalation ask this: a hidden tab
    /// is still the operator at their post (spec 2026-12-07 §1.3).</summary>
    Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Spec 2026-12-07 §2.2: whether the member has a connection that is not hidden. Only the push gate asks this: a forgotten
    /// background tab must not stop the push to the phone. A connection that never reports its visibility counts as active.</summary>
    Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
}

/// <summary>The pod's own answer: the hub registry already has one entry per connection, so there is nothing to keep besides it. It is the
/// presence with <c>Valkey:Areas:Presence</c> off (the member is seen only on the pod that answers) and the fallback of the shared one.</summary>
internal sealed class LocalAppMemberPresence(AppHubConnections connections) : IAppMemberPresence
{
    public void Connected(Guid tenantId, Guid memberId, string connectionId)
    {
    }

    public void Disconnected(Guid tenantId, Guid memberId, string connectionId)
    {
    }

    public Task VisibilityChangedAsync(Guid tenantId, Guid memberId, string connectionId, bool visible, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        Task.FromResult(connections.HasMember(tenantId, memberId));

    // No threshold here: the pod's registry is the truth about its own connections.
    public Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        Task.FromResult(connections.HasActiveMember(tenantId, memberId));
}
