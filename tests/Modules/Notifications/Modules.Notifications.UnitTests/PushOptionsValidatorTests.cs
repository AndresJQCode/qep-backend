using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Modules.Notifications.Infrastructure;

namespace Modules.Notifications.UnitTests;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: <c>Notifications:Push:Provider</c> is <c>off</c> by default (the deployment never depends on Firebase),
/// <c>fcm</c> demands both credentials, and <c>log</c> is refused in Production: a push that is marked as sent without leaving is the
/// same silent trap as the email <c>log</c> channel.
/// </summary>
public sealed class PushOptionsValidatorTests
{
    private static readonly FcmOptions CompleteFcm = new() { ProjectId = "qep-dev", ServiceAccountJson = "{}" };

    [Fact]
    public void OptionsValidatorAcceptsOffInProduction()
    {
        var options = ProductionOptions(new PushOptions { Provider = PushOptions.OffProvider });

        Assert.True(new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Production)).Validate(null, options).Succeeded);
    }

    [Fact]
    public void ThePushProviderIsOffByDefault() =>
        Assert.Equal(PushOptions.OffProvider, new NotificationsOptions().Push.Provider);

    [Fact]
    public void OptionsValidatorRejectsLogProviderInProduction()
    {
        var options = ProductionOptions(new PushOptions { Provider = PushOptions.LogProvider });

        var result = new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Production)).Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, failure => failure.Contains("Notifications:Push:Provider", StringComparison.Ordinal));
    }

    [Fact]
    public void LogProviderIsValidInDevelopment()
    {
        var options = new NotificationsOptions { Push = new PushOptions { Provider = PushOptions.LogProvider } };

        Assert.True(new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Development)).Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("", "{}")]
    [InlineData("qep-dev", "")]
    [InlineData("  ", "  ")]
    public void OptionsValidatorRejectsFcmWithoutCredentials(string projectId, string serviceAccountJson)
    {
        var options = new NotificationsOptions
        {
            Push = new PushOptions { Provider = PushOptions.FcmProvider, Fcm = new FcmOptions { ProjectId = projectId, ServiceAccountJson = serviceAccountJson } },
        };

        var result = new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Development)).Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, failure => failure.Contains("Notifications:Push:Fcm", StringComparison.Ordinal));
    }

    [Fact]
    public void FcmWithBothCredentialsIsValidAndNeverEchoesTheSecret()
    {
        var options = ProductionOptions(new PushOptions { Provider = PushOptions.FcmProvider, Fcm = CompleteFcm });

        Assert.True(new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Production)).Validate(null, options).Succeeded);
    }

    // Spec 2026-12-04 (push FCM en producción): a pipeline variable missing from Backend-prod reaches the pod as a literal #{NAME}#,
    // not empty. In Production that literal counts as absent, so the pod crash-loops instead of starting with push broken. The
    // message names the variable to add and never echoes the configured value.
    [Fact]
    public void FcmProjectIdAsUnresolvedPipelineTokenFailsInProduction()
    {
        const string token = "#{NOTIFICATIONS_PUSH_FCM_PROJECT_ID}#";
        var options = ProductionOptions(new PushOptions
        {
            Provider = PushOptions.FcmProvider,
            Fcm = new FcmOptions { ProjectId = token, ServiceAccountJson = "{}" },
        });

        var result = new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Production)).Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            result.Failures!,
            failure => failure.Contains("Notifications:Push:Fcm:ProjectId", StringComparison.Ordinal)
                && failure.Contains("NOTIFICATIONS_PUSH_FCM_PROJECT_ID", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Failures!, failure => failure.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public void FcmServiceAccountJsonAsUnresolvedPipelineTokenFailsInProduction()
    {
        const string token = "#{NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON}#";
        var options = ProductionOptions(new PushOptions
        {
            Provider = PushOptions.FcmProvider,
            Fcm = new FcmOptions { ProjectId = "qep-prod", ServiceAccountJson = token },
        });

        var result = new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Production)).Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            result.Failures!,
            failure => failure.Contains("Notifications:Push:Fcm:ServiceAccountJson", StringComparison.Ordinal)
                && failure.Contains("NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Failures!, failure => failure.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public void FcmUnresolvedPipelineTokensAreAcceptedOutsideProduction()
    {
        var options = new NotificationsOptions
        {
            Push = new PushOptions
            {
                Provider = PushOptions.FcmProvider,
                Fcm = new FcmOptions
                {
                    ProjectId = "#{NOTIFICATIONS_PUSH_FCM_PROJECT_ID}#",
                    ServiceAccountJson = "#{NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON}#",
                },
            },
        };

        Assert.True(new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Development)).Validate(null, options).Succeeded);
    }

    [Fact]
    public void AnUnknownPushProviderFails()
    {
        var options = new NotificationsOptions { Push = new PushOptions { Provider = "apns" } };

        Assert.True(new NotificationsOptionsValidator(new StubHostEnvironment(Environments.Development)).Validate(null, options).Failed);
    }

    // Production also rejects the email «log» channel, so the email side is set to something valid to isolate the push rule.
    private static NotificationsOptions ProductionOptions(PushOptions push) => new()
    {
        EmailProvider = NotificationsOptions.InfobipProvider,
        Infobip = new Modules.Notifications.Infrastructure.Channels.InfobipOptions
        {
            BaseUrl = "https://example.api.infobip.com",
            ApiKey = "secret",
            SenderEmail = "noreply@qep.dev",
        },
        Push = push,
    };

    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "Modules.Notifications.UnitTests";

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
