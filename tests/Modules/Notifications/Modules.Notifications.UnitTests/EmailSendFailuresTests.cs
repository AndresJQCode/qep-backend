using System.Net;
using Modules.Notifications.Infrastructure.Messaging;

namespace Modules.Notifications.UnitTests;

/// <summary>Qué fallos del proveedor de correo se reintentan y cuáles cierran el mensaje como fallido.</summary>
public sealed class EmailSendFailuresTests
{
    public static TheoryData<Exception> TransientFailures => new()
    {
        new HttpRequestException("network down", null, null),
        new HttpRequestException("x", null, HttpStatusCode.RequestTimeout),
        new HttpRequestException("x", null, HttpStatusCode.TooManyRequests),
        new HttpRequestException("x", null, HttpStatusCode.InternalServerError),
        new HttpRequestException("x", null, HttpStatusCode.BadGateway),
        new HttpRequestException("x", null, HttpStatusCode.ServiceUnavailable),
        new HttpRequestException("x", null, HttpStatusCode.GatewayTimeout),
        new TaskCanceledException(
            "The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.",
            new TimeoutException()),
    };

    public static TheoryData<Exception> PermanentFailures => new()
    {
        new HttpRequestException("x", null, HttpStatusCode.BadRequest),
        new HttpRequestException("x", null, HttpStatusCode.Unauthorized),
        new HttpRequestException("x", null, HttpStatusCode.Forbidden),
        new HttpRequestException("x", null, HttpStatusCode.NotFound),
        new HttpRequestException("x", null, HttpStatusCode.UnprocessableEntity),
        new InvalidOperationException("render"),
    };

    [Theory]
    [MemberData(nameof(TransientFailures))]
    public void ATransientProviderFailureIsRetried(Exception failure) =>
        Assert.True(EmailSendFailures.IsTransient(failure));

    [Theory]
    [MemberData(nameof(PermanentFailures))]
    public void APermanentProviderFailureIsNotRetried(Exception failure) =>
        Assert.False(EmailSendFailures.IsTransient(failure));
}
