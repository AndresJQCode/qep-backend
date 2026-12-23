using Microsoft.Extensions.Logging;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Qep.Testing;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Projects → Notifications: la prefactura por correo sobre <c>IEmailChannel</c> (spec 2026-12-23, tarjeta 659). Un fallo del canal es
/// <c>Failed</c> y el log lleva sólo el tipo de la excepción: ni la dirección, ni la nota, ni el enlace con su token.
/// </summary>
public sealed class ProjectPreInvoiceEmailSenderTests
{
    private const string Address = "compras@verde.co";
    private const string Token = "abc_DEF-123xyz";
    private const string Note = "Gracias por tu confianza";

    private static ProjectPreInvoiceEmail Email() => new(
        Address,
        "Verde SAS",
        7,
        "Portal de pacientes",
        "Anticipo",
        4570000m,
        "USD",
        "es-CO",
        new ProjectBillingAccount("Bancolombia", "100-USD", "USD"),
        Note,
        new Uri($"https://app.example.com/prefactura/verde#token={Token}"));

    [Fact]
    public async Task ASuccessfulSendIsSentWithTheRenderedMessage()
    {
        var channel = new RecordingEmailChannel();
        var sender = new ProjectPreInvoiceEmailSender(channel, Logger(new CapturingLoggerProvider()));

        var result = await sender.SendAsync(Email(), CancellationToken.None);

        Assert.Equal(ProjectPreInvoiceEmailResult.Sent, result);
        var message = Assert.Single(channel.SentTo(Address));
        Assert.Equal("Verde SAS te envía la prefactura 7", message.Subject);
        Assert.Contains("por US$ 4.570.000,00", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Número: 100-USD", message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"/prefactura/verde#token={Token}", message.TextBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3819533.33, "por $ 3.819.533,33")]
    [InlineData(3819533, "por $ 3.819.533")]
    public async Task APesoTotalShowsItsCentsOnlyWhenItHasThem(double total, string expected)
    {
        var channel = new RecordingEmailChannel();
        var sender = new ProjectPreInvoiceEmailSender(channel, Logger(new CapturingLoggerProvider()));

        await sender.SendAsync(Email() with { Total = (decimal)total, Currency = "COP" }, CancellationToken.None);

        var body = Assert.Single(channel.SentTo(Address)).TextBody;
        Assert.Contains(expected, body, StringComparison.Ordinal);
        Assert.DoesNotContain(expected + ",", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChannelFailureIsFailedAndLogsOnlyTheExceptionType()
    {
        var channel = new RecordingEmailChannel();
        channel.FailFor(Address);
        var logs = new CapturingLoggerProvider();
        var sender = new ProjectPreInvoiceEmailSender(channel, Logger(logs));

        var result = await sender.SendAsync(Email(), CancellationToken.None);

        Assert.Equal(ProjectPreInvoiceEmailResult.Failed, result);
        var entry = Assert.Single(logs.Entries);
        Assert.Contains(nameof(HttpRequestException), entry, StringComparison.Ordinal);
        foreach (var secret in new[] { Address, Token, "prefactura/verde", Note, RecordingEmailChannel.FailureText })
        {
            Assert.DoesNotContain(secret, entry, StringComparison.Ordinal);
        }
    }

    private static ILogger<ProjectPreInvoiceEmailSender> Logger(CapturingLoggerProvider provider) =>
        new LoggerFactory([provider]).CreateLogger<ProjectPreInvoiceEmailSender>();
}
