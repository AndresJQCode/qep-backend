using Bootstrapper.Realtime;
using Bootstrapper.Valkey;
using Bootstrapper.Valkey.Presence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// Spec 2026-11-22 D-1: «does this member have QEP open?» across pods, from <c>qep:rt:online:{tenantId}</c>. A new tenant per test so the
/// tests do not cross inside the class container; the clock is manual because the read window is measured with it. <c>Connected</c> and
/// <c>Disconnected</c> are not awaited (they never hold the hub), so what they write is polled for up to 2 s.
/// </summary>
public sealed class ValkeyAppMemberPresenceTests(ValkeyPlainServer server) : IClassFixture<ValkeyPlainServer>
{
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoPodsSeeEachOthersMembers()
    {
        var clock = new ManualTimeProvider();
        await using var podA = await Pod.StartAsync(ConnectionString(), clock);
        await using var podB = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();

        podA.Open("a-1", tenant, member);

        await PollAsync(podB, tenant, member, expected: true);
    }

    [Fact]
    public async Task WithoutHeartbeatItIsDisconnectedAfterNinetySeconds()
    {
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        pod.Open("a-1", tenant, member);
        await PollAsync(pod, tenant, member, expected: true);

        clock.Advance(TimeSpan.FromSeconds(91));

        Assert.False(await pod.Presence.IsConnectedAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task TheHeartbeatKeepsItConnected()
    {
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        pod.Open("a-1", tenant, member);
        await PollAsync(pod, tenant, member, expected: true);

        clock.Advance(TimeSpan.FromSeconds(60));
        await pod.Heartbeat.BeatAsync(Ct);
        clock.Advance(TimeSpan.FromSeconds(60));

        Assert.True(await pod.Presence.IsConnectedAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task DisconnectingWithAnotherLocalTabKeepsIt()
    {
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        pod.Open("a-1", tenant, member);
        pod.Open("a-2", tenant, member);
        await PollAsync(pod, tenant, member, expected: true);

        pod.Close("a-1", tenant, member);
        // Nothing to await: give it the time a ZREM would need before looking.
        await Task.Delay(300, Ct);
        Assert.True(await pod.Presence.IsConnectedAsync(tenant, member, Ct));

        pod.Close("a-2", tenant, member);
        await PollAsync(pod, tenant, member, expected: false);
    }

    // Own container: stopping it would leave the rest of the class without Valkey.
    [Fact]
    public async Task WhenValkeyFailsItReadsTheLocalRegistry()
    {
        await using var container = await ValkeyTestServer.StartAsync(withProductionAcl: false, Ct);
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ValkeyTestServer.ConnectionString(container, asQep: false), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        pod.Open("a-1", tenant, member);
        await PollAsync(pod, tenant, member, expected: true);

        await container.StopAsync(Ct);

        Assert.True(await pod.Presence.IsConnectedAsync(tenant, member, Ct));
        Assert.False(await pod.Presence.IsConnectedAsync(tenant, Guid.NewGuid(), Ct));
    }

    // Spec 2026-12-07 §2.3: «active» lives in qep:rt:active:{tenantId}:{memberId}, one entry per connection, scored by its activity mark.
    [Fact]
    public async Task AHiddenConnectionIsNotActiveOnAnotherPod()
    {
        var clock = new ManualTimeProvider();
        await using var podA = await Pod.StartAsync(ConnectionString(), clock);
        await using var podB = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        podA.Open("a-1", tenant, member);
        await PollActiveAsync(podB, tenant, member, expected: true);

        await podA.HideAsync("a-1", tenant, member);

        Assert.False(await podB.Presence.IsActiveAsync(tenant, member, Ct));
        // WMS and the escalation keep reading the old question: a hidden tab is still QEP open.
        Assert.True(await podB.Presence.IsConnectedAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task AVisibleTabOnAnotherPodKeepsTheMemberActive()
    {
        var clock = new ManualTimeProvider();
        await using var podA = await Pod.StartAsync(ConnectionString(), clock);
        await using var podB = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        podA.Open("a-1", tenant, member);
        podB.Open("b-1", tenant, member);
        await PollActiveAsync(podA, tenant, member, expected: true);
        await Task.Delay(300, Ct);

        await podA.HideAsync("a-1", tenant, member);

        Assert.True(await podA.Presence.IsActiveAsync(tenant, member, Ct));
        await podB.HideAsync("b-1", tenant, member);
        Assert.False(await podA.Presence.IsActiveAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task WithoutHeartbeatActivityExpiresAtTheThreshold()
    {
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        pod.Open("a-1", tenant, member);
        await PollActiveAsync(pod, tenant, member, expected: true);

        clock.Advance(TimeSpan.FromSeconds(61));

        Assert.False(await pod.Presence.IsActiveAsync(tenant, member, Ct));
        Assert.True(await pod.Presence.IsConnectedAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task TheHeartbeatRefreshesOnlyConnectionsThatAreNotHidden()
    {
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var hiddenMember = Guid.NewGuid();
        var visibleMember = Guid.NewGuid();
        pod.Open("a-1", tenant, hiddenMember);
        pod.Open("a-2", tenant, visibleMember);
        await PollActiveAsync(pod, tenant, hiddenMember, expected: true);
        await PollActiveAsync(pod, tenant, visibleMember, expected: true);
        await pod.HideAsync("a-1", tenant, hiddenMember);

        clock.Advance(TimeSpan.FromSeconds(45));
        await pod.Heartbeat.BeatAsync(Ct);
        clock.Advance(TimeSpan.FromSeconds(45));

        // 90 s after its first mark, the visible one is alive because the beat renewed it; the hidden one was not brought back.
        Assert.True(await pod.Presence.IsActiveAsync(tenant, visibleMember, Ct));
        Assert.False(await pod.Presence.IsActiveAsync(tenant, hiddenMember, Ct));
    }

    [Fact]
    public async Task ClosingATabRemovesOnlyItsActiveEntry()
    {
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ConnectionString(), clock);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        pod.Open("a-1", tenant, member);
        pod.Open("a-2", tenant, member);
        await PollActiveAsync(pod, tenant, member, expected: true);
        await Task.Delay(300, Ct);

        pod.Close("a-1", tenant, member);
        await Task.Delay(300, Ct);
        Assert.True(await pod.Presence.IsActiveAsync(tenant, member, Ct));

        pod.Close("a-2", tenant, member);
        await PollActiveAsync(pod, tenant, member, expected: false);
    }

    [Fact]
    public async Task TheThresholdComesFromTheOptions()
    {
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ConnectionString(), clock, thresholdSeconds: 45);
        var tenant = Guid.NewGuid();
        var member = Guid.NewGuid();
        pod.Open("a-1", tenant, member);
        await PollActiveAsync(pod, tenant, member, expected: true);

        clock.Advance(TimeSpan.FromSeconds(44));
        Assert.True(await pod.Presence.IsActiveAsync(tenant, member, Ct));

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(await pod.Presence.IsActiveAsync(tenant, member, Ct));
    }

    [Fact]
    public async Task ActiveFallsBackToThisPodWhenValkeyIsDown()
    {
        await using var container = await ValkeyTestServer.StartAsync(withProductionAcl: false, Ct);
        var clock = new ManualTimeProvider();
        await using var pod = await Pod.StartAsync(ValkeyTestServer.ConnectionString(container, asQep: false), clock);
        var tenant = Guid.NewGuid();
        var visible = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        pod.Open("a-1", tenant, visible);
        pod.Open("a-2", tenant, hidden);
        await PollActiveAsync(pod, tenant, visible, expected: true);
        await pod.HideAsync("a-2", tenant, hidden);

        await container.StopAsync(Ct);

        Assert.True(await pod.Presence.IsActiveAsync(tenant, visible, Ct));
        Assert.False(await pod.Presence.IsActiveAsync(tenant, hidden, Ct));
        Assert.False(await pod.Presence.IsActiveAsync(tenant, Guid.NewGuid(), Ct));
    }

    private string ConnectionString() => ValkeyTestServer.ConnectionString(server.Container, asQep: false);

    private static async Task PollAsync(Pod pod, Guid tenant, Guid member, bool expected)
    {
        var deadline = DateTime.UtcNow + PollTimeout;
        while (true)
        {
            var connected = await pod.Presence.IsConnectedAsync(tenant, member, Ct);
            if (connected == expected || DateTime.UtcNow >= deadline)
            {
                Assert.True(connected == expected, $"Presence did not reach {expected} within {PollTimeout}.");
                return;
            }

            await Task.Delay(50, Ct);
        }
    }

    private static async Task PollActiveAsync(Pod pod, Guid tenant, Guid member, bool expected)
    {
        var deadline = DateTime.UtcNow + PollTimeout;
        while (true)
        {
            var active = await pod.Presence.IsActiveAsync(tenant, member, Ct);
            if (active == expected || DateTime.UtcNow >= deadline)
            {
                Assert.True(active == expected, $"Active did not reach {expected} within {PollTimeout}.");
                return;
            }

            await Task.Delay(50, Ct);
        }
    }

    /// <summary>One pod: its multiplexer, its app hub registry, the presence and the heartbeat, as <c>AddQepValkey</c> wires them.</summary>
    private sealed class Pod : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly ValkeyConnection _connection;
        private readonly AppHubConnections _connections;

        private Pod(
            ServiceProvider provider,
            ValkeyConnection connection,
            AppHubConnections connections,
            ValkeyAppMemberPresence presence,
            AppPresenceHeartbeatWorker heartbeat)
        {
            _provider = provider;
            _connection = connection;
            _connections = connections;
            Presence = presence;
            Heartbeat = heartbeat;
        }

        public ValkeyAppMemberPresence Presence { get; }

        public AppPresenceHeartbeatWorker Heartbeat { get; }

        public static async Task<Pod> StartAsync(string connectionString, TimeProvider clock, int thresholdSeconds = 60)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Valkey"] = connectionString })
                .Build();
            var provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
            var factory = provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>();
            var options = Options.Create(new ValkeyOptions { Enabled = true, OperationTimeoutMs = ValkeyTestServer.OperationTimeoutMs, Areas = { Presence = true } });
            var connection = new ValkeyConnection(configuration, options, NullLogger<ValkeyConnection>.Instance);
            var gateway = new ValkeyGateway(
                connection, options, new ValkeyMetrics(factory, connection), NullLogger<ValkeyGateway>.Instance);
            await connection.StartAsync(Ct);

            var connections = new AppHubConnections();
            var presenceOptions = Options.Create(new AppPresenceOptions { InactivityThresholdSeconds = thresholdSeconds });
            return new Pod(
                provider,
                connection,
                connections,
                new ValkeyAppMemberPresence(new LocalAppMemberPresence(connections), connections, gateway, clock, presenceOptions),
                new AppPresenceHeartbeatWorker(
                    connections, gateway, clock, presenceOptions, NullLogger<AppPresenceHeartbeatWorker>.Instance));
        }

        /// <summary>What the hub does on connect: register, then announce.</summary>
        public void Open(string connectionId, Guid tenantId, Guid memberId)
        {
            _connections.Register(connectionId, tenantId, memberId);
            Presence.Connected(tenantId, memberId, connectionId);
        }

        /// <summary>What <c>AppHub.ReportVisibility(false)</c> does: the registry first, then the awaited write, only when the state changed.</summary>
        public async Task HideAsync(string connectionId, Guid tenantId, Guid memberId)
        {
            if (_connections.TrySetHidden(connectionId, hidden: true))
            {
                await Presence.VisibilityChangedAsync(tenantId, memberId, connectionId, visible: false, Ct);
            }
        }

        /// <summary>What the hub does on disconnect: drop from the registry first, so <c>HasMember</c> sees the other tabs.</summary>
        public void Close(string connectionId, Guid tenantId, Guid memberId)
        {
            _connections.Remove(connectionId);
            Presence.Disconnected(tenantId, memberId, connectionId);
        }

        public async ValueTask DisposeAsync()
        {
            Heartbeat.Dispose();
            await _connection.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }
}
