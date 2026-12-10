using Bootstrapper.Realtime;

namespace Bootstrapper.UnitTests.Realtime;

/// <summary>
/// Spec 2026-11-22 D-1: whether a member has QEP open, read from the pod's own app hub registry. The registry already counts one entry per
/// connection, so closing one of two tabs must keep the member connected and closing the last one must not.
/// </summary>
public sealed class LocalAppMemberPresenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AConnectedMemberIsConnected()
    {
        var connections = new AppHubConnections();
        var presence = new LocalAppMemberPresence(connections);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        connections.Register("tab-1", tenant, member);
        presence.Connected(tenant, member, "tab-1");

        Assert.True(await presence.IsConnectedAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task ClosingTheOnlyTabDisconnects()
    {
        var connections = new AppHubConnections();
        var presence = new LocalAppMemberPresence(connections);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        connections.Register("tab-1", tenant, member);

        connections.Remove("tab-1");
        presence.Disconnected(tenant, member, "tab-1");

        Assert.False(await presence.IsConnectedAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task ClosingOneOfTwoTabsKeepsItConnected()
    {
        var connections = new AppHubConnections();
        var presence = new LocalAppMemberPresence(connections);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        connections.Register("tab-1", tenant, member);
        connections.Register("tab-2", tenant, member);

        connections.Remove("tab-1");
        presence.Disconnected(tenant, member, "tab-1");

        Assert.True(await presence.IsConnectedAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task AnotherTenantIsNotConnected()
    {
        var connections = new AppHubConnections();
        var presence = new LocalAppMemberPresence(connections);
        var member = Guid.NewGuid();
        connections.Register("tab-1", Guid.NewGuid(), member);

        Assert.False(await presence.IsConnectedAsync(Guid.NewGuid(), member, Ct));
    }

    // Spec 2026-12-07 §2.1: a connection is born active, so Android and an old web (which never report) count as today.
    [Fact]
    public async Task AConnectionThatNeverReportsIsActive()
    {
        var connections = new AppHubConnections();
        var presence = new LocalAppMemberPresence(connections);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        connections.Register("tab-1", tenant, member);

        Assert.True(await presence.IsActiveAsync(tenant, member, Ct));
    }

    // WMS and the escalation keep asking IsConnectedAsync: a hidden tab is still QEP open (spec §1.3).
    [Fact]
    public async Task AHiddenConnectionIsConnectedButNotActive()
    {
        var connections = new AppHubConnections();
        var presence = new LocalAppMemberPresence(connections);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        connections.Register("tab-1", tenant, member);

        Assert.True(connections.TrySetHidden("tab-1", hidden: true));

        Assert.True(await presence.IsConnectedAsync(tenant, member, Ct));
        Assert.False(await presence.IsActiveAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task AnotherVisibleTabKeepsTheMemberActive()
    {
        var connections = new AppHubConnections();
        var presence = new LocalAppMemberPresence(connections);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        connections.Register("tab-1", tenant, member);
        connections.Register("tab-2", tenant, member);

        connections.TrySetHidden("tab-1", hidden: true);

        Assert.True(await presence.IsActiveAsync(tenant, member, Ct));
        connections.TrySetHidden("tab-2", hidden: true);
        Assert.False(await presence.IsActiveAsync(tenant, member, Ct));
    }

    [Fact]
    public void SettingTheSameStateOrAnUnknownConnectionChangesNothing()
    {
        var connections = new AppHubConnections();
        connections.Register("tab-1", Guid.NewGuid(), Guid.NewGuid());

        Assert.False(connections.TrySetHidden("tab-1", hidden: false));
        Assert.False(connections.TrySetHidden("nope", hidden: true));
        Assert.True(connections.TrySetHidden("tab-1", hidden: true));
        Assert.False(connections.TrySetHidden("tab-1", hidden: true));
    }
}
