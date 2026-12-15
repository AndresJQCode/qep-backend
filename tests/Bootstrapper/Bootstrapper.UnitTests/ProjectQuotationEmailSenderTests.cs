using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Quotations → Notifications: la cotización de proyecto por correo sobre <c>IEmailChannel</c> (spec 2026-12-15 de envío, D-8). Un
/// fallo del canal es <c>Failed</c> y nunca llega al llamador como excepción; el log lleva sólo el tipo de la excepción: el mensaje del
/// proveedor puede traer la dirección, y el cuerpo del correo trae el token.
/// </summary>
public sealed class ProjectQuotationEmailSenderTests
{
    private const string Address = "ana@cliente.co";
    private const string Token = "abc_DEF-123xyz";

    private static ProjectQuotationEmail Email() => new(
        Address,
        "Verde SAS",
        "COT-000123",
        "Portal de pacientes",
        "15/01/2027",
        new Uri($"https://app.example.com/cotizacion/verde#token={Token}"),
        "es-419");

    [Fact]
    public async Task ASuccessfulSendIsSentWithTheRenderedMessage()
    {
        var channel = new FakeChannel();
        var sender = new ProjectQuotationEmailSender(channel, new ListLogger<ProjectQuotationEmailSender>());

        var result = await sender.SendAsync(Email(), CancellationToken.None);

        Assert.Equal(ProjectQuotationEmailResult.Sent, result);
        var message = Assert.Single(channel.Sent);
        Assert.Equal(Address, message.ToAddress);
        Assert.Equal("Verde SAS te envía la cotización COT-000123", message.Subject);
        Assert.Contains($"/cotizacion/verde#token={Token}", message.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChannelFailureIsFailedAndLogsOnlyTheExceptionType()
    {
        var logger = new ListLogger<ProjectQuotationEmailSender>();
        var sender = new ProjectQuotationEmailSender(new FakeChannel { Throw = true }, logger);

        var result = await sender.SendAsync(Email(), CancellationToken.None);

        Assert.Equal(ProjectQuotationEmailResult.Failed, result);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(nameof(HttpRequestException), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Address, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("cotizacion/verde", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeChannel.FailureMessage, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATimeoutIsFailedToo()
    {
        var logger = new ListLogger<ProjectQuotationEmailSender>();
        var sender = new ProjectQuotationEmailSender(new FakeChannel { TimeOut = true }, logger);

        var result = await sender.SendAsync(Email(), CancellationToken.None);

        Assert.Equal(ProjectQuotationEmailResult.Failed, result);
        Assert.Contains(nameof(TaskCanceledException), Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledRequestStillPropagatesTheCancellation()
    {
        var sender = new ProjectQuotationEmailSender(new FakeChannel { TimeOut = true }, new ListLogger<ProjectQuotationEmailSender>());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(Email(), cancelled.Token));
    }

    private sealed class FakeChannel : IEmailChannel
    {
        public const string FailureMessage = "provider said ana@cliente.co is blocked";

        public List<EmailMessage> Sent { get; } = [];

        public bool Throw { get; init; }

        public bool TimeOut { get; init; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (TimeOut)
            {
                throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.");
            }

            if (Throw)
            {
                throw new HttpRequestException(FailureMessage);
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
