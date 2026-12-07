using System.Security.Claims;
using Bootstrapper.Realtime;
using BuildingBlocks.Application.Realtime;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Tenancy.Application;

namespace Bootstrapper.UnitTests.Realtime;

/// <summary>Spec 2026-12-07 §2.5: <c>ReportVisibility(visible)</c> keeps the visibility per connection in the hub registry and tells the
/// shared presence only when the state changed. It is not a connection event for the observers: hiding a tab is not closing QEP.</summary>
public sealed class AppHubVisibilityTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Member = Guid.CreateVersion7();

    [Fact]
    public async Task ReportingHiddenThenVisibleTogglesTheConnection()
    {
        var (hub, connections, presence, _) = NewHub();
        await hub.OnConnectedAsync();
        Assert.True(connections.HasActiveMember(Tenant, Member));

        await hub.ReportVisibility(false);
        Assert.False(connections.HasActiveMember(Tenant, Member));
        Assert.True(connections.HasMember(Tenant, Member));

        await hub.ReportVisibility(true);
        Assert.True(connections.HasActiveMember(Tenant, Member));
        Assert.Equal([("conn-1", false), ("conn-1", true)], presence.Visibility);
    }

    [Fact]
    public async Task RepeatingTheSameStateWritesNothing()
    {
        var (hub, _, presence, _) = NewHub();
        await hub.OnConnectedAsync();

        await hub.ReportVisibility(true);
        await hub.ReportVisibility(false);
        await hub.ReportVisibility(false);

        Assert.Equal([("conn-1", false)], presence.Visibility);
    }

    [Fact]
    public async Task ReportingVisibilityDoesNotNotifyObservers()
    {
        var (hub, _, _, observer) = NewHub();
        await hub.OnConnectedAsync();
        var before = observer.Calls.ToList();

        await hub.ReportVisibility(false);
        await hub.ReportVisibility(true);

        Assert.Equal(before, observer.Calls);
    }

    [Fact]
    public async Task AFailingPresenceNeverBreaksTheReport()
    {
        var (hub, connections, presence, _) = NewHub();
        await hub.OnConnectedAsync();
        presence.Throws = true;

        await hub.ReportVisibility(false);

        Assert.False(connections.HasActiveMember(Tenant, Member));
    }

    private static (AppHub Hub, AppHubConnections Connections, CountingPresence Presence, CountingObserver Observer) NewHub()
    {
        var connections = new AppHubConnections();
        var presence = new CountingPresence(connections);
        var observer = new CountingObserver();
        var context = new RecordingHubContext();
        var hub = new AppHub(
            new FixedMemberships(Member),
            [],
            connections,
            new AppHubDispatcher(context, connections),
            new NoPresence(),
            presence,
            new FixedMemberNames(),
            new NoPublisher(),
            NullLogger<AppHub>.Instance,
            [observer],
            new FixedClock())
        {
            Context = new TestCallerContext("conn-1", Tenant, Guid.CreateVersion7()),
            Groups = context.AddedGroups,
        };
        return (hub, connections, presence, observer);
    }

    private sealed class CountingPresence(AppHubConnections connections) : IAppMemberPresence
    {
        private readonly LocalAppMemberPresence _local = new(connections);

        public bool Throws { get; set; }

        public List<(string ConnectionId, bool Visible)> Visibility { get; } = [];

        public void Connected(Guid tenantId, Guid memberId, string connectionId)
        {
        }

        public void Disconnected(Guid tenantId, Guid memberId, string connectionId)
        {
        }

        public Task VisibilityChangedAsync(Guid tenantId, Guid memberId, string connectionId, bool visible, CancellationToken cancellationToken)
        {
            Visibility.Add((connectionId, visible));
            return Throws ? throw new InvalidOperationException("Valkey is down.") : Task.CompletedTask;
        }

        public Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            _local.IsConnectedAsync(tenantId, memberId, cancellationToken);

        public Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            _local.IsActiveAsync(tenantId, memberId, cancellationToken);
    }

    private sealed class CountingObserver : IAppMemberConnectionObserver
    {
        public List<string> Calls { get; } = [];

        public Task OnConnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken)
        {
            Calls.Add("connected");
            return Task.CompletedTask;
        }

        public Task OnDisconnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken)
        {
            Calls.Add("disconnected");
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : BuildingBlocks.Application.IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
    }

    private sealed class FixedMemberships(Guid member) : IMembershipDirectory
    {
        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>?>([]);

        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(member);

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([member]);
    }

    private sealed class NoPresence : IRealtimePresence
    {
        public Task<IReadOnlyList<Guid>> SetComposingAsync(Guid tenantId, string topic, Guid memberId, string connectionId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Guid>> ClearAsync(Guid tenantId, string topic, Guid memberId, string connectionId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Guid>> ReadAsync(Guid tenantId, string topic, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);
    }

    private sealed class NoPublisher : IRealtimePublisher
    {
        public Task PublishAsync(Guid tenantId, string topic, string kind, object payload, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class TestCallerContext(string connectionId, Guid tenantId, Guid subject) : HubCallerContext
    {
        public override string ConnectionId => connectionId;

        public override string? UserIdentifier => subject.ToString("D");

        public override ClaimsPrincipal? User { get; } = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("qep_sub", subject.ToString("D")), new Claim("tenant_id", tenantId.ToString("D"))], "test"));

        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } = new FeatureCollection();

        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
        }
    }
}
