using System.Text.Json;
using Modules.Notifications.Domain;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 §2 (rebanada 2 de Proyectos): the bell of the lead when an estimator passes the scope of a project quotation to
/// pricing. The payload is armed the way Quotations writes it (<c>leadMemberId</c> and <c>submittedByMemberId</c> are already
/// members), and the entry keeps only the keys the screen draws. The key of the entry is the quotation and the version the step
/// left, so a republished message finds the entry already there and a second «Pasar a precio» after a return notifies again.
/// </summary>
public sealed class InAppProjectsTests
{
    private const string Consumer = "notifications.in-app.projects";
    private const string SubmittedEvent = "quotations.project-quotation.scope-submitted.v1";

    private static string SubmittedPayload(Guid tenantId, Guid quotationId, Guid leadMemberId, Guid submittedByMemberId, long version) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            quotationId,
            quotationNumber = "QUO-2026-0001",
            name = "Portal de pacientes",
            leadMemberId,
            submittedByMemberId,
            version,
            occurredAt = DateTimeOffset.UtcNow,
        });

    [Fact]
    public async Task ScopeSubmittedCreatesOneEntryForTheLead()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterProjectsOwnerAsync(factory, database.GetConnectionString());
        var lead = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var (estimator, _) = await SeedMemberAsync(database.GetConnectionString(), tenantId, "Estela Estimadora");
        var quotationId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, quotationId, lead, estimator, version: 3));

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Equal(lead, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.ProjectQuotationScopeSubmitted), entry.Kind);
        Assert.Equal(quotationId, entry.ResourceId);
        Assert.Equal(["name", "quotationId", "quotationNumber", "submittedByMemberId"], KeysOf(entry.Data));
        Assert.Equal("QUO-2026-0001", entry.Data.GetProperty("quotationNumber").GetString());
        Assert.Equal("Portal de pacientes", entry.Data.GetProperty("name").GetString());
        Assert.Equal(estimator, entry.Data.GetProperty("submittedByMemberId").GetGuid());
        Assert.Equal($"project-quotation:{quotationId:D}:scope-submitted:3", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        var notice = Assert.Single(publisher.Published);
        Assert.Equal((tenantId, lead, "notificationsChanged"), (notice.TenantId, notice.MemberId, notice.Kind));
    }

    [Fact]
    public async Task ARepublishedMessageDoesNotDuplicateTheEntry()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterProjectsOwnerAsync(factory, database.GetConnectionString());
        var lead = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var quotationId = Guid.CreateVersion7();
        var payload = SubmittedPayload(tenantId, quotationId, lead, Guid.CreateVersion7(), version: 3);
        await InsertOutboxAsync(database.GetConnectionString(), SubmittedEvent, payload);
        await DrainAsync(factory, Consumer);

        // The same payload in another message (a republished event) is still the same entry.
        var again = await InsertOutboxAsync(database.GetConnectionString(), SubmittedEvent, payload);
        await DrainAsync(factory, Consumer);

        Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Single(publisher.Published);
        Assert.NotNull((await FindInboxAsync(database.GetConnectionString(), Consumer, again))!.ProcessedAt);
    }

    [Fact]
    public async Task TheLeadWhoSubmitsHimselfGetsNoEntry()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterProjectsOwnerAsync(factory, database.GetConnectionString());
        var lead = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, Guid.CreateVersion7(), lead, lead, version: 3));

        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(database.GetConnectionString(), Consumer, messageId))!.ProcessedAt);
        Assert.Empty(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Empty(publisher.Published);
    }

    [Fact]
    public async Task ASecondSubmissionAfterAReturnNotifiesAgain()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterProjectsOwnerAsync(factory, database.GetConnectionString());
        var lead = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var estimator = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, quotationId, lead, estimator, version: 3));
        // The lead returned it (version 4), the estimator edited it (5) and passed it again (6).
        await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, quotationId, lead, estimator, version: 6));

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(database.GetConnectionString(), tenantId);
        Assert.Equal(2, entries.Count);
        Assert.Equal(
            [$"project-quotation:{quotationId:D}:scope-submitted:3", $"project-quotation:{quotationId:D}:scope-submitted:6"],
            entries.Select(entry => entry.DedupeKey).Order(StringComparer.Ordinal));
    }

    private const string RespondedEvent = "quotations.project-quotation.client-responded.v1";

    private static string RespondedPayload(Guid tenantId, Guid quotationId, Guid leadMemberId, long version) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            quotationId,
            quotationNumber = "QUO-2026-0001",
            name = "Portal de pacientes",
            leadMemberId,
            answer = "ChangesRequested",
            version,
            occurredAt = DateTimeOffset.UtcNow,
        });

    // Spec 792: sólo el líder; el mismo hecho en otro mensaje no duplica y otra versión avisa de nuevo.
    [Fact]
    public async Task AClientResponseCreatesOneEntryForTheLead()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterProjectsOwnerAsync(factory, database.GetConnectionString());
        var lead = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        await SeedMemberAsync(database.GetConnectionString(), tenantId, "Estela Estimadora");
        var quotationId = Guid.CreateVersion7();
        var payload = RespondedPayload(tenantId, quotationId, lead, version: 7);
        var messageId = await InsertOutboxAsync(database.GetConnectionString(), RespondedEvent, payload);

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Equal(lead, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.ProjectQuotationClientResponded), entry.Kind);
        Assert.Equal(quotationId, entry.ResourceId);
        Assert.Equal(["answer", "name", "quotationId", "quotationNumber"], KeysOf(entry.Data));
        Assert.Equal("ChangesRequested", entry.Data.GetProperty("answer").GetString());
        Assert.Equal($"project-quotation:{quotationId:D}:client-responded:7", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        var notice = Assert.Single(publisher.Published);
        Assert.Equal((tenantId, lead, "notificationsChanged"), (notice.TenantId, notice.MemberId, notice.Kind));

        await InsertOutboxAsync(database.GetConnectionString(), RespondedEvent, payload);
        await DrainAsync(factory, Consumer);
        Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));

        await InsertOutboxAsync(
            database.GetConnectionString(), RespondedEvent, RespondedPayload(tenantId, quotationId, lead, version: 8));
        await DrainAsync(factory, Consumer);
        Assert.Equal(2, (await EntriesAsync(database.GetConnectionString(), tenantId)).Count);
    }

    private const string TimerEvent = "projects.timer.running-long.v1";

    private static string TimerPayload(Guid tenantId, Guid timerId, Guid memberId, Guid projectId, Guid storyId, DateTimeOffset startedAt) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            timerId,
            memberId,
            projectId,
            storyId,
            storyKey = "HU-7",
            startedAt,
            occurredAt = startedAt.AddHours(8),
        });

    [Fact]
    public async Task TimerRunningLongCreatesOneEntryForTheTimerOwner()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var timerId = Guid.CreateVersion7();
        var projectId = Guid.CreateVersion7();
        var storyId = Guid.CreateVersion7();
        var startedAt = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(), TimerEvent, TimerPayload(tenantId, timerId, owner, projectId, storyId, startedAt));

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Equal(owner, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.ProjectTimerRunningLong), entry.Kind);
        Assert.Equal(storyId, entry.ResourceId);
        Assert.Equal(["projectId", "startedAt", "storyId", "storyKey"], KeysOf(entry.Data));
        Assert.Equal(projectId, entry.Data.GetProperty("projectId").GetGuid());
        Assert.Equal(storyId, entry.Data.GetProperty("storyId").GetGuid());
        Assert.Equal("HU-7", entry.Data.GetProperty("storyKey").GetString());
        Assert.Equal(startedAt, entry.Data.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal($"project-timer-running-long:{timerId:D}", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        var notice = Assert.Single(publisher.Published);
        Assert.Equal((tenantId, owner, "notificationsChanged"), (notice.TenantId, notice.MemberId, notice.Kind));
    }

    [Fact]
    public async Task ARepublishedTimerMessageDoesNotDuplicateTheEntry()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var payload = TimerPayload(
            tenantId, Guid.CreateVersion7(), owner, Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow.AddHours(-8));
        await InsertOutboxAsync(database.GetConnectionString(), TimerEvent, payload);
        await DrainAsync(factory, Consumer);

        var again = await InsertOutboxAsync(database.GetConnectionString(), TimerEvent, payload);
        await DrainAsync(factory, Consumer);

        Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Single(publisher.Published);
        Assert.NotNull((await FindInboxAsync(database.GetConnectionString(), Consumer, again))!.ProcessedAt);
    }

    [Fact]
    public async Task ANewTimerOfTheSameStoryNotifiesAgain()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var projectId = Guid.CreateVersion7();
        var storyId = Guid.CreateVersion7();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var startedAt = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        await InsertOutboxAsync(database.GetConnectionString(), TimerEvent, TimerPayload(tenantId, first, owner, projectId, storyId, startedAt));
        await InsertOutboxAsync(
            database.GetConnectionString(), TimerEvent, TimerPayload(tenantId, second, owner, projectId, storyId, startedAt.AddDays(1)));

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(database.GetConnectionString(), tenantId);
        Assert.Equal(2, entries.Count);
        Assert.Equal(
            new[] { $"project-timer-running-long:{first:D}", $"project-timer-running-long:{second:D}" }.Order(StringComparer.Ordinal),
            entries.Select(entry => entry.DedupeKey).Order(StringComparer.Ordinal));
    }
}
