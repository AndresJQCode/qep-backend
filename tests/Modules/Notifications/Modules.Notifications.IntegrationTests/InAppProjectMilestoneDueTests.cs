using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Qep.Testing;
using static Modules.Notifications.IntegrationTests.HrBirthdayTestSupport;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 2026-12-22 §2 (tarjeta 641): the bell of whoever administers billing when a milestone by date becomes due.
/// <c>projects.milestone.due.v1</c> is armed the way Projects writes it (no recipients: the consumer resolves them) and drained by the
/// real consumer with the real adapter of Bootstrapper, so who gets the entry is decided by the real roles of Tenancy and Authorization.
/// The key of the entry is the charge, never the message.
/// </summary>
public sealed class InAppProjectMilestoneDueTests
{
    private const string Consumer = "notifications.in-app.projects";
    private const string DueEvent = "projects.milestone.due.v1";

    private static string DuePayload(Guid tenantId, Guid chargeId, Guid? projectId = null, Guid? milestoneId = null) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            projectId = projectId ?? Guid.CreateVersion7(),
            projectName = "Portal de pacientes",
            milestoneId = milestoneId ?? Guid.CreateVersion7(),
            milestoneName = "Cierre",
            chargeId,
            dueOn = "2027-03-31",
            occurredAt = DateTimeOffset.UtcNow,
        });

    /// <summary>A role of the company (a row of <c>authorization.roles</c>) that grants only what is given.</summary>
    private static async Task SeedRoleAsync(string connectionString, Guid tenantId, string key, params string[] permissions)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO "authorization".roles (id, tenant_id, key, display_name, description, version, created_at, updated_at, permissions)
            VALUES (@id, @tenant, @key, @key, 'Rol de la prueba', 1, now(), now(), @permissions)
            """,
            ("id", Guid.CreateVersion7()),
            ("tenant", tenantId),
            ("key", key),
            ("permissions", permissions));
    }

    private static Task SetMembershipAsync(string connectionString, Guid memberId, string role, string state) =>
        ExecuteAsync(
            connectionString,
            "UPDATE tenancy.memberships SET roles = ARRAY[@role]::text[], state = @state WHERE id = @id",
            ("id", memberId),
            ("role", role),
            ("state", state));

    /// <summary>The real adapter behind a switch: while <see cref="Fails"/> is on, reading the recipients throws (the provoked failure);
    /// otherwise it delegates to the real <c>ProjectBillingNoticeRecipients</c>, so the retry is not a double.</summary>
    private sealed class RecipientsFailure
    {
        public volatile bool Fails;
    }

    private sealed class SwitchableRecipients(IProjectBillingNoticeRecipients real, RecipientsFailure failure) : IProjectBillingNoticeRecipients
    {
        public Task<IReadOnlyList<Guid>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            failure.Fails
                ? throw new InvalidOperationException("The recipients are down.")
                : real.ListAsync(tenantId, cancellationToken);
    }

    // The recipients are read before the transaction opens and a failure is never swallowed: the message stays unprocessed with no entry
    // and no live notice, and when its lease expires the retry (healthy read, the real adapter) leaves the entries.
    [Fact]
    public async Task IfTheRecipientsCannotBeReadTheMessageIsRetriedAndNothingIsLost()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        var failure = new RecipientsFailure { Fails = true };
        using var factory = new NotificationsApiFactory(
            connectionString,
            configureServices: services =>
            {
                services.RemoveAll<IRealtimeMemberPublisher>();
                services.AddSingleton<IRealtimeMemberPublisher>(publisher);
                TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                var real = services.Single(descriptor => descriptor.ServiceType == typeof(IProjectBillingNoticeRecipients));
                services.Remove(real);
                services.AddSingleton(failure);
                services.AddScoped<IProjectBillingNoticeRecipients>(provider => new SwitchableRecipients(
                    (IProjectBillingNoticeRecipients)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), failure));
            });
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        var messageId = await InsertOutboxAsync(connectionString, DueEvent, DuePayload(tenantId, Guid.CreateVersion7()));

        await DrainAsync(factory, Consumer);

        var failed = await FindInboxAsync(connectionString, Consumer, messageId);
        Assert.Null(failed!.ProcessedAt);
        Assert.Empty(await EntriesAsync(connectionString, tenantId));
        Assert.Empty(publisher.Published);

        // The lease expires and the read is healthy again.
        failure.Fails = false;
        await PutInboxAsync(connectionString, Consumer, messageId, processedAt: null, DateTimeOffset.UtcNow.AddMinutes(-1), failed.Attempts);
        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, messageId))!.ProcessedAt);
        Assert.Equal(owner, Assert.Single(await EntriesAsync(connectionString, tenantId)).MemberId);
        Assert.Single(publisher.Published);
    }

    // CA-1: the owner (admin) and a member whose own role grants projects.billing.manage; not an advisor, not a suspended or removed
    // membership even with the admin role.
    [Fact]
    public async Task EveryActiveMemberWhoManagesBillingGetsOneEntryAndNobodyElse()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        await SeedRoleAsync(connectionString, tenantId, "cobranza", "projects.billing.manage");
        var (billing, _) = await SeedMemberAsync(connectionString, tenantId, "Cobranza");
        await SetMembershipAsync(connectionString, billing, "cobranza", "Active");
        await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var (suspended, _) = await SeedMemberAsync(connectionString, tenantId, "Suspendido");
        await SetMembershipAsync(connectionString, suspended, "admin", "Suspended");
        var (removed, _) = await SeedMemberAsync(connectionString, tenantId, "Retirado");
        await SetMembershipAsync(connectionString, removed, "admin", "Removed");
        var chargeId = Guid.CreateVersion7();
        var projectId = Guid.CreateVersion7();
        var milestoneId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(
            connectionString, DueEvent, DuePayload(tenantId, chargeId, projectId, milestoneId));

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(connectionString, tenantId);
        Assert.Equal(new[] { owner, billing }.Order(), entries.Select(entry => entry.MemberId).Order());
        Assert.All(entries, entry =>
        {
            Assert.Equal(nameof(InAppNotificationKind.ProjectMilestoneDue), entry.Kind);
            Assert.Equal(chargeId, entry.ResourceId);
            Assert.Equal(["chargeId", "dueOn", "milestoneId", "milestoneName", "projectId", "projectName"], KeysOf(entry.Data));
            Assert.Equal(chargeId, entry.Data.GetProperty("chargeId").GetGuid());
            Assert.Equal("2027-03-31", entry.Data.GetProperty("dueOn").GetString());
            Assert.Equal(milestoneId, entry.Data.GetProperty("milestoneId").GetGuid());
            Assert.Equal("Cierre", entry.Data.GetProperty("milestoneName").GetString());
            Assert.Equal(projectId, entry.Data.GetProperty("projectId").GetGuid());
            Assert.Equal("Portal de pacientes", entry.Data.GetProperty("projectName").GetString());
            Assert.Equal($"project-milestone-due:{chargeId:D}", entry.DedupeKey);
            Assert.Equal(messageId, entry.SourceMessageId);
        });
        Assert.Equal(
            new[] { owner, billing }.Order(),
            publisher.Published.Select(notice => notice.MemberId).Order());
        Assert.All(publisher.Published, notice => Assert.Equal((tenantId, "notificationsChanged"), (notice.TenantId, notice.Kind)));
    }

    // CA-2: the key is the charge. The same body in two messages with different ids leaves one entry per member and one live notice each.
    [Fact]
    public async Task ARepublishedEventAddsNoSecondEntry()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        await SeedRoleAsync(connectionString, tenantId, "cobranza", "projects.billing.manage");
        var (billing, _) = await SeedMemberAsync(connectionString, tenantId, "Cobranza");
        await SetMembershipAsync(connectionString, billing, "cobranza", "Active");
        var payload = DuePayload(tenantId, Guid.CreateVersion7());
        await InsertOutboxAsync(connectionString, DueEvent, payload);
        await DrainAsync(factory, Consumer);

        var again = await InsertOutboxAsync(connectionString, DueEvent, payload);
        await DrainAsync(factory, Consumer);

        Assert.Equal(new[] { owner, billing }.Order(), (await EntriesAsync(connectionString, tenantId)).Select(entry => entry.MemberId).Order());
        Assert.Equal(2, publisher.Published.Count);
        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, again))!.ProcessedAt);
    }

    // The milestone ids repeat between quotations: another charge of another project with the same milestone id is another notice.
    [Fact]
    public async Task TheSameMilestoneIdInAnotherProjectNotifiesToo()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = NewFactory(connectionString, new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        var milestoneId = Guid.CreateVersion7();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, DueEvent, DuePayload(tenantId, first, Guid.CreateVersion7(), milestoneId));
        await InsertOutboxAsync(connectionString, DueEvent, DuePayload(tenantId, second, Guid.CreateVersion7(), milestoneId));

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(connectionString, tenantId);
        Assert.All(entries, entry => Assert.Equal(owner, entry.MemberId));
        Assert.Equal(
            new[] { $"project-milestone-due:{first:D}", $"project-milestone-due:{second:D}" }.Order(StringComparer.Ordinal),
            entries.Select(entry => entry.DedupeKey).Order(StringComparer.Ordinal));
    }

    // CA-3: the recipients are asked by the tenant of the event. The other tenant also has an owner with admin: it must still get nothing.
    [Fact]
    public async Task AnotherTenantGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        var (otherTenantId, otherOwnerUserId, _) = await RegisterOwnerAsync(factory);
        var otherOwner = await MemberIdOfAsync(connectionString, otherTenantId, otherOwnerUserId);
        await InsertOutboxAsync(connectionString, DueEvent, DuePayload(tenantId, Guid.CreateVersion7()));

        await DrainAsync(factory, Consumer);

        Assert.Equal(owner, Assert.Single(await EntriesAsync(connectionString, tenantId)).MemberId);
        Assert.Empty(await EntriesAsync(connectionString, otherTenantId));
        Assert.DoesNotContain(publisher.Published, notice => notice.TenantId == otherTenantId || notice.MemberId == otherOwner);
    }

    // Spec 2026-12-09 §2.6 (Q8): the guard is already in the base class; this fixes it for this event.
    [Fact]
    public async Task ATenantBeingDeletedGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterOwnerAsync(factory);
        var messageId = await InsertOutboxAsync(connectionString, DueEvent, DuePayload(tenantId, Guid.CreateVersion7()));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, tenantId);

        await DrainAsync(factory, Consumer);

        Assert.Empty(await EntriesAsync(connectionString, tenantId));
        Assert.Empty(publisher.Published);
        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, messageId))!.ProcessedAt);
    }

    // CA-1, as the screen sees it: the owner reads the notice from the bell route with its six keys; an advisor reads an empty bell.
    // Leaves the evidence of the contract (the keys are fixed by this spec, and the frontend card is built against them).
    [Fact]
    public async Task TheBellServesTheMilestoneNoticeToWhoManagesBilling()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = NewFactory(connectionString, new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var (_, advisorUserId) = await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var chargeId = Guid.CreateVersion7();
        var projectId = Guid.CreateVersion7();
        var milestoneId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, DueEvent, DuePayload(tenantId, chargeId, projectId, milestoneId));
        await DrainAsync(factory, Consumer);

        using var ownerClient = ClientFor(factory, tenantId, ownerUserId);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{tenantId}/notifications");
        using var response = await ownerClient.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(1, page.GetProperty("unreadCount").GetInt32());
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal("ProjectMilestoneDue", item.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("readAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("resolvedAt").ValueKind);
        var data = item.GetProperty("data");
        Assert.Equal(["chargeId", "dueOn", "milestoneId", "milestoneName", "projectId", "projectName"], KeysOf(data));
        Assert.Equal(projectId, data.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", data.GetProperty("projectName").GetString());
        Assert.Equal(milestoneId, data.GetProperty("milestoneId").GetGuid());
        Assert.Equal("Cierre", data.GetProperty("milestoneName").GetString());
        Assert.Equal(chargeId, data.GetProperty("chargeId").GetGuid());
        Assert.Equal("2027-03-31", data.GetProperty("dueOn").GetString());
        await ApiEvidence.WriteAsync("InAppProjects_milestone_due_notice.json", request, null, response);

        using var advisorClient = ClientFor(factory, tenantId, advisorUserId);
        var advisor = await advisorClient.GetAsync($"/api/v1/tenants/{tenantId}/notifications", TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.OK, advisor.StatusCode);
        var advisorPage = await advisor.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Empty(advisorPage.GetProperty("items").EnumerateArray());
        Assert.Equal(0, advisorPage.GetProperty("unreadCount").GetInt32());
    }

    [Fact]
    public async Task WithNobodyToTellTheMessageIsProcessedWithNoEntry()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        await SetMembershipAsync(connectionString, owner, "advisor", "Active");
        var messageId = await InsertOutboxAsync(connectionString, DueEvent, DuePayload(tenantId, Guid.CreateVersion7()));

        await DrainAsync(factory, Consumer);

        Assert.Empty(await EntriesAsync(connectionString, tenantId));
        Assert.Empty(publisher.Published);
        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, messageId))!.ProcessedAt);
    }
}
