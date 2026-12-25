using System.Text.Json;
using Modules.Notifications.Domain;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 2026-12-23 §2.9 (tarjeta 653): the bell of whoever administers billing when the draft of a monthly cut is ready.
/// <c>projects.billing-cut.ready.v1</c> is armed the way Projects writes it (no recipients: the consumer resolves them) and drained by the
/// real consumer with the real adapter of Bootstrapper. The key of the entry is the charge, never the message. The failed read of the
/// recipients, the tenant being deleted and nobody to tell are the same code that <see cref="InAppProjectMilestoneDueTests"/> already proves.
/// </summary>
public sealed class InAppProjectCutReadyTests
{
    private const string Consumer = "notifications.in-app.projects";
    private const string CutEvent = "projects.billing-cut.ready.v1";

    // CA-2: one entry and one live notice per person, however many times the same body arrives; the owner of another tenant also holds the
    // permission and must get nothing.
    [Fact]
    public async Task EveryActiveMemberWhoManagesBillingGetsOneEntryAndNobodyElse()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, ownerUserId, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        await SeedRoleAsync(connectionString, tenantId, "cobranza", "projects.billing.manage");
        var (billing, _) = await SeedMemberAsync(connectionString, tenantId, "Cobranza");
        await SetMembershipAsync(connectionString, billing, "cobranza", "Active");
        await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var (otherTenantId, _, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var projectId = Guid.CreateVersion7();
        var chargeId = Guid.CreateVersion7();
        var payload = JsonSerializer.Serialize(new
        {
            tenantId,
            projectId,
            projectName = "Portal de pacientes",
            chargeId,
            cutOn = "2027-02-28",
            occurredAt = DateTimeOffset.UtcNow,
        });
        var messageId = await InsertOutboxAsync(connectionString, CutEvent, payload);

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(connectionString, tenantId);
        Assert.Equal(new[] { owner, billing }.Order(), entries.Select(entry => entry.MemberId).Order());
        Assert.All(entries, entry =>
        {
            Assert.Equal(nameof(InAppNotificationKind.ProjectCutReady), entry.Kind);
            Assert.Equal(chargeId, entry.ResourceId);
            Assert.Equal(["chargeId", "cutOn", "projectId", "projectName"], KeysOf(entry.Data));
            Assert.Equal(chargeId, entry.Data.GetProperty("chargeId").GetGuid());
            Assert.Equal("2027-02-28", entry.Data.GetProperty("cutOn").GetString());
            Assert.Equal(projectId, entry.Data.GetProperty("projectId").GetGuid());
            Assert.Equal("Portal de pacientes", entry.Data.GetProperty("projectName").GetString());
            Assert.Equal($"project-cut-ready:{chargeId:D}", entry.DedupeKey);
            Assert.Equal(messageId, entry.SourceMessageId);
        });
        Assert.Empty(await EntriesAsync(connectionString, otherTenantId));

        var again = await InsertOutboxAsync(connectionString, CutEvent, payload);
        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, again))!.ProcessedAt);
        Assert.Equal(2, (await EntriesAsync(connectionString, tenantId)).Count);
        Assert.Equal(
            new[] { owner, billing }.Order(),
            publisher.Published.Select(notice => notice.MemberId).Order());
        Assert.All(publisher.Published, notice => Assert.Equal((tenantId, "notificationsChanged"), (notice.TenantId, notice.Kind)));
    }
}
