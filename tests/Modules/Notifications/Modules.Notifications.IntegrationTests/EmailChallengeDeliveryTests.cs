using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Identity.Application;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Messaging;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 2026-12-11: con los reintentos de un fallo transitorio, un mensaje con código puede llegar al envío cuando el
/// código ya venció. El correo dice cuánto vale, así que ese envío no se hace.
/// </summary>
public sealed class EmailChallengeDeliveryTests
{
    private const string Consumer = "notifications.email-challenge-email";

    [Fact]
    public async Task ACodeThatAlreadyExpiredIsNotSentAndTheMessageIsClosedAsFailed()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(database.GetConnectionString(), channel);
        _ = factory.Services;
        var challengeId = Guid.NewGuid();
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(),
            IdentityIntegrationEvents.EmailChallengeRequested,
            ChallengePayload(challengeId),
            DateTimeOffset.UtcNow - EmailChallengeService.Lifetime - TimeSpan.FromMinutes(1));

        await NewWorker(factory).DrainAsync(TestContext.Current.CancellationToken);

        Assert.Empty(channel.Sent);
        var notification = Assert.Single(
            await NotificationsForAsync(database.GetConnectionString(), challengeId, EmailChallengeEmailTemplate.TemplateRef));
        Assert.Equal(("Failed", EmailChallengeDeliveryWorker.CodeExpiredReason), (notification.Status, notification.FailureReason));
        var inbox = await FindInboxAsync(database.GetConnectionString(), Consumer, messageId);
        Assert.NotNull(inbox?.ProcessedAt);
    }

    [Fact]
    public async Task ACodeWithinItsLifetimeIsStillSent()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(database.GetConnectionString(), channel);
        _ = factory.Services;
        var challengeId = Guid.NewGuid();
        await InsertOutboxAsync(
            database.GetConnectionString(),
            IdentityIntegrationEvents.EmailChallengeRequested,
            ChallengePayload(challengeId),
            DateTimeOffset.UtcNow - EmailChallengeService.Lifetime + TimeSpan.FromMinutes(2));

        await NewWorker(factory).DrainAsync(TestContext.Current.CancellationToken);

        Assert.Single(channel.Sent);
        var notification = Assert.Single(
            await NotificationsForAsync(database.GetConnectionString(), challengeId, EmailChallengeEmailTemplate.TemplateRef));
        Assert.Equal("Sent", notification.Status);
    }

    private static string ChallengePayload(Guid challengeId) =>
        JsonSerializer.Serialize(new { challengeId, email = "nuevo@example.com", code = "123456" });

    private static EmailChallengeDeliveryWorker NewWorker(NotificationsApiFactory factory) =>
        new(factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<ILogger<EmailChallengeDeliveryWorker>>());
}
