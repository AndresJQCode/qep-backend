using System.Security.Claims;
using System.Text.Json;
using Bootstrapper.Realtime;
using BuildingBlocks.Application.Realtime;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Tenancy.Application;

namespace Bootstrapper.UnitTests.Realtime;

/// <summary>Spec 2026-11-22 §9.1 and D-3: a member's own notices go to a group the hub joins from the connection's claims, so the client
/// never sends a member id and no <c>Subscribe</c> can ask for somebody else's group.</summary>
public sealed class AppHubMemberGroupTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Member = Guid.CreateVersion7();

    [Fact]
    public async Task OnConnectedJoinsTheMemberGroup()
    {
        var (hub, groups) = NewHub();

        await hub.OnConnectedAsync();

        Assert.Contains(("conn-1", RealtimeTopics.MemberGroupOf(Tenant, Member)), groups.Added);
        Assert.Equal($"{Tenant:D}:@member:{Member:D}", RealtimeTopics.MemberGroupOf(Tenant, Member));
    }

    [Fact]
    public async Task AMemberEnvelopeGoesToTheMemberGroupOnly()
    {
        var context = new RecordingHubContext();
        var dispatcher = new AppHubDispatcher(context, new AppHubConnections());
        var envelope = new RealtimeEnvelope(
            "notificationsChanged", Tenant, RealtimeTopics.MemberTopic, JsonSerializer.SerializeToElement(new { notificationId = (Guid?)null }), Member);

        await dispatcher.DispatchAsync(envelope, TestContext.Current.CancellationToken);

        var sent = Assert.Single(context.Sent);
        Assert.Equal("group:" + RealtimeTopics.MemberGroupOf(Tenant, Member), sent.ConnectionId);
        Assert.DoesNotContain(context.Sent, item => item.ConnectionId == "group:" + RealtimeTopics.GroupOf(Tenant, RealtimeTopics.MemberTopic));
    }

    [Fact]
    public async Task TheMemberGroupCannotBeSubscribed()
    {
        var (hub, groups) = NewHub();
        await hub.OnConnectedAsync();
        var other = Guid.CreateVersion7();

        var error = await Assert.ThrowsAsync<HubException>(() => hub.Subscribe("@member:" + other.ToString("D")));

        Assert.Equal(RealtimeTopics.ForbiddenCode, error.Message);
        Assert.DoesNotContain(groups.Added, item => item.Group.Contains(other.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheMemberGroupCannotBeUnsubscribed()
    {
        var (hub, groups) = NewHub();
        await hub.OnConnectedAsync();

        // A client that could leave its own group would stop receiving its alerts until the next reconnect.
        await hub.Unsubscribe("@member:" + Member.ToString("D"));
        await hub.Unsubscribe(RealtimeTopics.MemberTopic);

        Assert.Empty(groups.Removed);
    }

    [Fact]
    public async Task AnUnknownTopicIsRefusedWithTheGenericCode()
    {
        var (hub, _) = NewHub();
        await hub.OnConnectedAsync();

        var error = await Assert.ThrowsAsync<HubException>(() => hub.Subscribe("nadie:sabe"));

        Assert.Equal("realtime.topic_forbidden", error.Message);
        Assert.Equal("realtime.topic_forbidden", RealtimeTopics.ForbiddenCode);
    }

    [Fact]
    public void AnEnvelopeWithoutMemberIdStillDeserializes()
    {
        // What a pod from before this change publishes: no memberId at all.
        const string json = """{"kind":"supportTicketChanged","tenantId":"0190a000-0000-7000-8000-000000000001","topic":"support","payload":{}}""";

        var parsed = RealtimeEventJson.TryDeserialize(json);

        Assert.NotNull(parsed);
        Assert.Null(parsed.MemberId);
    }

    // Spec 2026-11-30 §6.1 (R3): el hub le cuenta a los módulos cuándo un miembro se conecta y cuándo cierra su última conexión del pod.
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OnConnectedTellsEveryObserverWithTheTime()
    {
        var observer = new RecordingObserver();
        var (hub, _) = NewHub(observer);

        await hub.OnConnectedAsync();

        Assert.Equal([("connected", Tenant, Member, Now)], observer.Calls);
    }

    [Fact]
    public async Task AnObserverThatFailsNeverRefusesTheConnection()
    {
        var (hub, groups) = NewHub(new RecordingObserver { Throws = true });

        await hub.OnConnectedAsync();
        await hub.OnDisconnectedAsync(null);

        Assert.Contains(("conn-1", RealtimeTopics.MemberGroupOf(Tenant, Member)), groups.Added);
    }

    [Fact]
    public async Task ClosingTheLastConnectionTellsTheObservers()
    {
        var observer = new RecordingObserver();
        var (hub, _) = NewHub(observer);
        await hub.OnConnectedAsync();

        await hub.OnDisconnectedAsync(null);

        Assert.Equal(("disconnected", Tenant, Member, Now), observer.Calls[^1]);
    }

    [Fact]
    public async Task ClosingOneOfTwoConnectionsOfThisPodTellsNobody()
    {
        var observer = new RecordingObserver();
        var connections = new AppHubConnections();
        var (hub, _) = NewHub(observer, connections);
        await hub.OnConnectedAsync();
        connections.Register("conn-2", Tenant, Member);

        await hub.OnDisconnectedAsync(null);

        Assert.DoesNotContain(observer.Calls, call => call.Kind == "disconnected");
    }

    private sealed class RecordingObserver : IAppMemberConnectionObserver
    {
        public bool Throws { get; init; }

        public List<(string Kind, Guid TenantId, Guid MemberId, DateTimeOffset At)> Calls { get; } = [];

        public Task OnConnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken) =>
            Record("connected", tenantId, memberId, at);

        public Task OnDisconnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken) =>
            Record("disconnected", tenantId, memberId, at);

        private Task Record(string kind, Guid tenantId, Guid memberId, DateTimeOffset at)
        {
            if (Throws)
            {
                throw new InvalidOperationException("The module's database is down.");
            }

            Calls.Add((kind, tenantId, memberId, at));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : BuildingBlocks.Application.IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private static (AppHub Hub, RecordingHubContext.RecordingGroups Groups) NewHub(
        IAppMemberConnectionObserver? observer = null, AppHubConnections? connections = null)
    {
        connections ??= new AppHubConnections();
        var context = new RecordingHubContext();
        var hub = new AppHub(
            new FixedMemberships(Member),
            [],
            connections,
            new AppHubDispatcher(context, connections),
            new NoPresence(),
            new LocalAppMemberPresence(connections),
            new FixedMemberNames(),
            new NoPublisher(),
            NullLogger<AppHub>.Instance,
            observer is null ? [] : [observer],
            new FixedClock())
        {
            Context = new TestCallerContext("conn-1", Tenant, Guid.CreateVersion7()),
            Groups = context.AddedGroups,
        };
        return (hub, context.AddedGroups);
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
