using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Messaging;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec Payroll 2026-12-14: the emails of a leave request, drained by hand (no hosted loop) so «sent once» does not depend on waiting for a
/// tick. Payloads are armed the way Payroll writes them: one message per recipient user (<c>subjectId</c>), whose email the worker resolves.
/// </summary>
public sealed class PayrollLeaveRequestEmailDeliveryTests
{
    private const string SubmittedConsumer = "notifications.payroll-leave-request-submitted-email";
    private const string ReviewedConsumer = "notifications.payroll-leave-request-reviewed-email";
    private const string SubmittedEvent = "payroll.leave-request.submitted.v1";
    private const string ReviewedEvent = "payroll.leave-request.reviewed.v1";

    private static NotificationsApiFactory NewFactory(string connectionString, RecordingEmailChannel channel) =>
        new(connectionString, channel, settings: new Dictionary<string, string> { ["Notifications:AppBaseUrl"] = "https://qep.example" });

    private static Task<bool> DrainAsync(NotificationsApiFactory factory, string consumer) =>
        factory.Services.GetServices<OutboxDeliveryWorker>()
            .Single(worker => worker.ConsumerName == consumer)
            .DrainAsync(TestContext.Current.CancellationToken);

    private static string SubmittedPayload(Guid tenantId, Guid subjectId, Guid requestId) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            subjectId,
            requestId,
            employeeId = Guid.CreateVersion7(),
            employeeName = "Ana Pérez",
            startDate = "2027-01-04",
            endDate = "2027-01-08",
            occurredAt = DateTimeOffset.UtcNow,
        });

    private static string ReviewedPayload(Guid tenantId, Guid subjectId, Guid requestId, string outcome, string? reason = null) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            subjectId,
            requestId,
            outcome,
            startDate = "2027-01-04",
            endDate = "2027-01-08",
            rejectionReason = reason,
            occurredAt = DateTimeOffset.UtcNow,
        });

    [Fact]
    public async Task TheSubmittedEmailGoesToTheApproverOnce()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = NewFactory(database.GetConnectionString(), channel);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);
        var requestId = Guid.CreateVersion7();
        await InsertOutboxAsync(database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, ownerUserId, requestId));

        await DrainAsync(factory, SubmittedConsumer);

        var message = Assert.Single(channel.Sent);
        Assert.Equal(email, message.ToAddress);
        Assert.Equal("Nueva solicitud de Ana Pérez", message.Subject);
        Assert.Contains($"https://qep.example/hr/requests/{requestId:D}", message.TextBody, StringComparison.Ordinal);
        Assert.Equal(
            new NotificationRow("Sent", email, null),
            Assert.Single(await NotificationsForAsync(
                database.GetConnectionString(), ownerUserId, PayrollLeaveRequestSubmittedEmailTemplate.TemplateRef)));

        // The message is processed: the next ticks do not send it again.
        await DrainAsync(factory, SubmittedConsumer);
        await DrainAsync(factory, SubmittedConsumer);
        Assert.Single(channel.Sent);
        Assert.Single(await NotificationsForAsync(
            database.GetConnectionString(), ownerUserId, PayrollLeaveRequestSubmittedEmailTemplate.TemplateRef));
    }

    [Fact]
    public async Task TheRejectedEmailCarriesTheReason()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = NewFactory(database.GetConnectionString(), channel);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);
        await InsertOutboxAsync(
            database.GetConnectionString(),
            ReviewedEvent,
            ReviewedPayload(tenantId, ownerUserId, Guid.CreateVersion7(), "Rejected", "No hay cupo en esas fechas"));

        await DrainAsync(factory, ReviewedConsumer);

        var message = Assert.Single(channel.Sent);
        Assert.Equal(email, message.ToAddress);
        Assert.Equal("Rechazaron tu solicitud", message.Subject);
        Assert.Contains("Motivo: «No hay cupo en esas fechas»", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("https://qep.example/payroll/my-requests", message.TextBody, StringComparison.Ordinal);
        Assert.Equal(
            new NotificationRow("Sent", email, null),
            Assert.Single(await NotificationsForAsync(
                database.GetConnectionString(), ownerUserId, PayrollLeaveRequestReviewedEmailTemplate.TemplateRef)));
    }

    [Theory]
    [InlineData("Approved", "Aprobaron tu solicitud")]
    [InlineData("Annulled", "Anularon tu solicitud")]
    public async Task TheApprovedAndAnnulledEmailsAnswerWithoutAReason(string outcome, string subject)
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = NewFactory(database.GetConnectionString(), channel);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        await InsertOutboxAsync(
            database.GetConnectionString(), ReviewedEvent, ReviewedPayload(tenantId, ownerUserId, Guid.CreateVersion7(), outcome));

        await DrainAsync(factory, ReviewedConsumer);

        var message = Assert.Single(channel.Sent);
        Assert.Equal(subject, message.Subject);
        Assert.DoesNotContain("Motivo", message.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheEmailDatesFollowTheTenantFormat()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = NewFactory(database.GetConnectionString(), channel);
        // register-tenant leaves the date pattern as yyyy-MM-dd.
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        await InsertOutboxAsync(
            database.GetConnectionString(), SubmittedEvent, SubmittedPayload(tenantId, ownerUserId, Guid.CreateVersion7()));

        await DrainAsync(factory, SubmittedConsumer);

        Assert.Contains("del 2027-01-04 al 2027-01-08", Assert.Single(channel.Sent).TextBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SubmittedEvent, SubmittedConsumer, "payroll.leave-request-submitted.v1")]
    [InlineData(ReviewedEvent, ReviewedConsumer, "payroll.leave-request-reviewed.v1")]
    public async Task ARecipientWithoutEmailIsFailedWithoutSending(string eventName, string consumer, string templateRef)
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = NewFactory(database.GetConnectionString(), channel);
        _ = factory.Services;
        var unknownUserId = Guid.CreateVersion7();
        var tenantId = Guid.CreateVersion7();
        var payload = eventName == SubmittedEvent
            ? SubmittedPayload(tenantId, unknownUserId, Guid.CreateVersion7())
            : ReviewedPayload(tenantId, unknownUserId, Guid.CreateVersion7(), "Approved");
        await InsertOutboxAsync(database.GetConnectionString(), eventName, payload);

        await DrainAsync(factory, consumer);

        Assert.Equal(
            new NotificationRow("Failed", string.Empty, "recipient_email_unavailable"),
            Assert.Single(await NotificationsForAsync(database.GetConnectionString(), unknownUserId, templateRef)));
        Assert.Empty(channel.Sent);
    }
}
