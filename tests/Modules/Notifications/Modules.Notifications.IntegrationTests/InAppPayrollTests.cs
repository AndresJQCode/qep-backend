using System.Net;
using System.Text.Json;
using Modules.Notifications.Domain;
using Qep.Testing;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec Payroll 2026-12-14: the bell of a leave request. An approver sees «{empleado} envió una solicitud» and the employee sees how it
/// was answered. The payloads are armed the way Payroll writes them (one message per recipient user, <c>subjectId</c>), and the entries keep
/// only the keys of the kind: never a type, a note or a file.
/// </summary>
public sealed class InAppPayrollTests
{
    private const string Consumer = "notifications.in-app.payroll";
    private const string SubmittedEvent = "payroll.leave-request.submitted.v1";
    private const string ReviewedEvent = "payroll.leave-request.reviewed.v1";

    // With <paramref name="extra"/> the payload also carries a type, notes and a file, which Payroll never sends: the consumer must not copy them.
    private static string SubmittedPayload(
        Guid tenantId, Guid subjectId, Guid requestId, string? extra = null, decimal? compensatedDays = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["tenantId"] = tenantId,
            ["subjectId"] = subjectId,
            ["requestId"] = requestId,
            ["employeeId"] = Guid.Parse("01900000-0000-7000-8000-0000000000e1"),
            ["employeeName"] = "Ana Pérez",
            ["startDate"] = "2027-01-04",
            ["endDate"] = "2027-01-08",
            ["compensatedDays"] = compensatedDays,
            ["occurredAt"] = DateTimeOffset.UtcNow,
        };
        if (extra is not null)
        {
            payload["type"] = extra;
            payload["notes"] = extra;
            payload["fileId"] = Guid.CreateVersion7();
        }

        return JsonSerializer.Serialize(payload);
    }

    private static string ReviewedPayload(
        Guid tenantId, Guid subjectId, Guid requestId, string outcome, string? reason = null, decimal? compensatedDays = null) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            subjectId,
            requestId,
            outcome,
            startDate = "2027-01-04",
            endDate = "2027-01-08",
            rejectionReason = reason,
            compensatedDays,
            occurredAt = DateTimeOffset.UtcNow,
        });

    private static IEnumerable<string> KeysOf(JsonElement data) =>
        data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);

    [Fact]
    public async Task ConsumerMapsSubmittedToPayrollLeaveRequestSubmitted()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var requestId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, ownerUserId, requestId));

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Equal(owner, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.PayrollLeaveRequestSubmitted), entry.Kind);
        Assert.Equal(requestId, entry.ResourceId);
        Assert.Equal(["compensatedDays", "employeeId", "employeeName", "endDate", "requestId", "startDate"], KeysOf(entry.Data));
        Assert.Equal(JsonValueKind.Null, entry.Data.GetProperty("compensatedDays").ValueKind);
        Assert.Equal(requestId, entry.Data.GetProperty("requestId").GetGuid());
        Assert.Equal("Ana Pérez", entry.Data.GetProperty("employeeName").GetString());
        Assert.Equal("2027-01-04", entry.Data.GetProperty("startDate").GetString());
        Assert.Equal("2027-01-08", entry.Data.GetProperty("endDate").GetString());
        Assert.Equal($"payroll-leave-request:{requestId:D}:submitted", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        var notice = Assert.Single(publisher.Published);
        Assert.Equal((tenantId, owner, "notificationsChanged"), (notice.TenantId, notice.MemberId, notice.Kind));
    }

    [Theory]
    [InlineData("Approved", nameof(InAppNotificationKind.PayrollLeaveRequestApproved), "approved", null)]
    [InlineData("Rejected", nameof(InAppNotificationKind.PayrollLeaveRequestRejected), "rejected", "No hay cupo")]
    [InlineData("Annulled", nameof(InAppNotificationKind.PayrollLeaveRequestAnnulled), "annulled", null)]
    public async Task ConsumerMapsEachReviewOutcomeToItsKind(string outcome, string kind, string suffix, string? reason)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var requestId = Guid.CreateVersion7();
        await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, requestId, outcome, reason));

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Equal(owner, entry.MemberId);
        Assert.Equal(kind, entry.Kind);
        Assert.Equal(requestId, entry.ResourceId);
        Assert.Equal($"payroll-leave-request:{requestId:D}:{suffix}", entry.DedupeKey);
        Assert.Equal("2027-01-04", entry.Data.GetProperty("startDate").GetString());
        if (outcome == "Rejected")
        {
            Assert.Equal(["compensatedDays", "endDate", "rejectionReason", "requestId", "startDate"], KeysOf(entry.Data));
            Assert.Equal(reason, entry.Data.GetProperty("rejectionReason").GetString());
        }
        else
        {
            Assert.Equal(["compensatedDays", "endDate", "requestId", "startDate"], KeysOf(entry.Data));
        }

        Assert.Equal(JsonValueKind.Null, entry.Data.GetProperty("compensatedDays").ValueKind);
    }

    [Fact]
    public async Task TheCompensatedDaysReachTheEntryOfBothEvents()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent,
            SubmittedPayload(tenantId, ownerUserId, Guid.CreateVersion7(), compensatedDays: 4.5m));
        await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent,
            ReviewedPayload(tenantId, ownerUserId, Guid.CreateVersion7(), "Approved", compensatedDays: 4.5m));

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(database.GetConnectionString(), tenantId);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal(4.5m, entry.Data.GetProperty("compensatedDays").GetDecimal()));
    }

    [Fact]
    public async Task ARetriedMessageDoesNotDuplicateTheEntry()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var requestId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, requestId, "Approved"));
        await DrainAsync(factory, Consumer);

        // A second claim of the same message (lost lease, other pod): the unique dedupe key absorbs it.
        await PutInboxAsync(
            database.GetConnectionString(), Consumer, messageId, processedAt: null, claimedUntil: DateTimeOffset.UtcNow.AddMinutes(-1), attempts: 1);
        await DrainAsync(factory, Consumer);

        Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Single(publisher.Published);
        Assert.NotNull((await FindInboxAsync(database.GetConnectionString(), Consumer, messageId))!.ProcessedAt);

        // The same request and outcome in another message (a republished event) is still the same entry.
        var again = await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, requestId, "Approved"));
        await DrainAsync(factory, Consumer);

        Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Single(publisher.Published);
        Assert.NotNull((await FindInboxAsync(database.GetConnectionString(), Consumer, again))!.ProcessedAt);

        // Another outcome of the same request is another entry.
        await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, requestId, "Annulled"));
        await DrainAsync(factory, Consumer);
        Assert.Equal(2, (await EntriesAsync(database.GetConnectionString(), tenantId)).Count);
    }

    [Fact]
    public async Task ARecipientWithoutActiveMembershipGetsNoEntry()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, _, _) = await RegisterOwnerAsync(factory);
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), "Approved"));

        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(database.GetConnectionString(), Consumer, messageId))!.ProcessedAt);
        Assert.Empty(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Empty(publisher.Published);
    }

    [Fact]
    public async Task ThePayloadExtrasNeverReachTheEntry()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, ownerUserId, Guid.CreateVersion7(), extra: "GeneralIllness"));

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Equal(["compensatedDays", "employeeId", "employeeName", "endDate", "requestId", "startDate"], KeysOf(entry.Data));
        Assert.DoesNotContain("GeneralIllness", entry.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("fileId", entry.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("subjectId", entry.Data.GetRawText(), StringComparison.Ordinal);
    }

    // Evidence of the card (type API): the bell's contract grows by four kinds and their data. Only seed data: the owner that
    // RegisterOwnerAsync creates and fixed values for the request.
    [Fact]
    public async Task TheBellListsTheFourLeaveRequestKindsWithTheirData()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var now = DateTimeOffset.UtcNow;
        await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, ownerUserId, Guid.Parse("01900000-0000-7000-8000-0000000000a1")), now.AddMinutes(-4));
        await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, Guid.Parse("01900000-0000-7000-8000-0000000000a2"), "Approved"), now.AddMinutes(-3));
        await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, Guid.Parse("01900000-0000-7000-8000-0000000000a3"), "Rejected", "No hay cupo en esas fechas"), now.AddMinutes(-2));
        await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, Guid.Parse("01900000-0000-7000-8000-0000000000a4"), "Annulled"), now.AddMinutes(-1));
        await DrainAsync(factory, Consumer);

        using var client = ClientFor(factory, tenantId, ownerUserId);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{tenantId}/notifications");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("Campana_avisos_de_solicitudes.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var items = page.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("kind").GetString()!, item => item.GetProperty("data"));
        Assert.Equal(
            [
                nameof(InAppNotificationKind.PayrollLeaveRequestAnnulled),
                nameof(InAppNotificationKind.PayrollLeaveRequestApproved),
                nameof(InAppNotificationKind.PayrollLeaveRequestRejected),
                nameof(InAppNotificationKind.PayrollLeaveRequestSubmitted),
            ],
            items.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["compensatedDays", "employeeId", "employeeName", "endDate", "requestId", "startDate"], KeysOf(items["PayrollLeaveRequestSubmitted"]));
        Assert.Equal(["compensatedDays", "endDate", "rejectionReason", "requestId", "startDate"], KeysOf(items["PayrollLeaveRequestRejected"]));
        Assert.Equal("No hay cupo en esas fechas", items["PayrollLeaveRequestRejected"].GetProperty("rejectionReason").GetString());
        Assert.Equal(["compensatedDays", "endDate", "requestId", "startDate"], KeysOf(items["PayrollLeaveRequestApproved"]));
        Assert.Equal(["compensatedDays", "endDate", "requestId", "startDate"], KeysOf(items["PayrollLeaveRequestAnnulled"]));
    }
}
