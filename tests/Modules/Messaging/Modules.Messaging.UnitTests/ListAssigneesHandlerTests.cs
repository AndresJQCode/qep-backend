using Modules.Messaging.Application;
using Modules.Messaging.Domain;

namespace Modules.Messaging.UnitTests;

/// <summary>The SPA has no membership id of its own (D-F1): the transfer list says which item is the caller, so the dialog
/// can leave them out without guessing. Spec 2026-12-06: each item also carries its teams and its open conversations.</summary>
public sealed class ListAssigneesHandlerTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Fact]
    public async Task MarksTheCallerAsMe()
    {
        var user = Guid.CreateVersion7();
        var ana = Guid.CreateVersion7();
        var luis = Guid.CreateVersion7();
        var membership = new FakeMembershipDirectory();
        membership.Active[(user, Tenant)] = ana;
        var handler = Handler(user, membership, new InMemoryTeamRepository(), new InMemoryConversationQueries(), new AssigneeDto(ana, "Ana"), new AssigneeDto(luis, "Luis"));

        var result = await handler.HandleAsync(new ListAssigneesQuery(Tenant), TestContext.Current.CancellationToken);

        Assert.Equal([ana, luis], result.Items.Select(item => item.MemberId));
        Assert.Equal([true, false], result.Items.Select(item => item.IsMe));
    }

    [Fact]
    public async Task NoItemIsMeWhenTheCallerHasNoActiveMembership()
    {
        var ana = Guid.CreateVersion7();
        var handler = Handler(
            Guid.CreateVersion7(), new FakeMembershipDirectory(), new InMemoryTeamRepository(), new InMemoryConversationQueries(), new AssigneeDto(ana, "Ana"));

        var result = await handler.HandleAsync(new ListAssigneesQuery(Tenant), TestContext.Current.CancellationToken);

        Assert.False(Assert.Single(result.Items).IsMe);
    }

    [Fact]
    public async Task EachAssigneeCarriesItsTeamsByNameAndItsOpenConversations()
    {
        var ana = Guid.CreateVersion7();
        var luis = Guid.CreateVersion7();
        var sales = Guid.CreateVersion7();
        var support = Guid.CreateVersion7();
        var teams = new InMemoryTeamRepository();
        teams.Memberships.AddRange([
            new TeamMembershipRow(ana, sales, "Ventas"),
            new TeamMembershipRow(ana, support, "Soporte"),
            new TeamMembershipRow(luis, sales, "Ventas"),
        ]);
        var conversations = new InMemoryConversationQueries();
        for (var index = 0; index < 4; index++)
        {
            conversations.Rows.Add(Row(ana, ConversationStatus.Open));
        }

        conversations.Rows.Add(Row(ana, ConversationStatus.Resolved));
        conversations.Rows.Add(Row(null, ConversationStatus.Open));
        var handler = Handler(Guid.CreateVersion7(), new FakeMembershipDirectory(), teams, conversations, new AssigneeDto(ana, "Ana"), new AssigneeDto(luis, "Luis"));

        var result = await handler.HandleAsync(new ListAssigneesQuery(Tenant), TestContext.Current.CancellationToken);

        var first = result.Items[0];
        Assert.Equal([new AssigneeTeamDto(support, "Soporte"), new AssigneeTeamDto(sales, "Ventas")], first.Teams);
        Assert.Equal(4, first.OpenConversations);
        Assert.Equal([new AssigneeTeamDto(sales, "Ventas")], result.Items[1].Teams);
        Assert.Equal(0, result.Items[1].OpenConversations);
    }

    [Fact]
    public async Task AnAssigneeWithoutTeamsOrConversationsGetsAnEmptyListAndZero()
    {
        var ana = Guid.CreateVersion7();
        var handler = Handler(
            Guid.CreateVersion7(), new FakeMembershipDirectory(), new InMemoryTeamRepository(), new InMemoryConversationQueries(), new AssigneeDto(ana, "Ana"));

        var result = await handler.HandleAsync(new ListAssigneesQuery(Tenant), TestContext.Current.CancellationToken);

        var item = Assert.Single(result.Items);
        Assert.NotNull(item.Teams);
        Assert.Empty(item.Teams);
        Assert.Equal(0, item.OpenConversations);
    }

    [Fact]
    public async Task TheHandlerAsksEachSourceOnce()
    {
        var people = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
        var teams = new InMemoryTeamRepository();
        teams.Memberships.AddRange(people.Select(person => new TeamMembershipRow(person, Guid.CreateVersion7(), "Equipo")));
        var conversations = new InMemoryConversationQueries();
        var handler = Handler(
            Guid.CreateVersion7(),
            new FakeMembershipDirectory(),
            teams,
            conversations,
            new AssigneeDto(people[0], "Ana"),
            new AssigneeDto(people[1], "Beatriz"),
            new AssigneeDto(people[2], "Carlos"));

        await handler.HandleAsync(new ListAssigneesQuery(Tenant), TestContext.Current.CancellationToken);

        Assert.Equal(1, teams.ListMembershipsCalls);
        Assert.Equal(1, conversations.CountOpenByAssigneeCalls);
    }

    private static ConversationRow Row(Guid? assignedTo, ConversationStatus status) => new(
        Guid.CreateVersion7(), Tenant, Guid.CreateVersion7(), UserId: null, WaId: "573001234567", Username: null, "Laura",
        CustomerId: null, assignedTo, status, 0,
        null, null, null, null, null, null, null,
        DateTimeOffset.UnixEpoch, 1);

    private static ListAssigneesHandler Handler(
        Guid user, FakeMembershipDirectory membership, InMemoryTeamRepository teams, InMemoryConversationQueries conversations, params AssigneeDto[] items)
    {
        var context = new FakeExecutionContext(Tenant, user, MessagingPermissions.ConversationManage);
        return new ListAssigneesHandler(new StubAssignees(items), teams, conversations, new FakeTenantModules(), context, new CallerMembership(membership, context));
    }

    private sealed class StubAssignees(IReadOnlyList<AssigneeDto> items) : IMessagingAssignees
    {
        public Task<bool> CanReplyAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(items.Any(item => item.MemberId == memberId));

        public Task<IReadOnlyList<AssigneeDto>> ListAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(items);
    }
}
