using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Modules.Messaging.Application;
using Modules.Messaging.Infrastructure.Realtime;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-11 CA-3 (control): mientras la conexión no llega a <c>LISTEN</c> (base caída, cadena mala), el backoff sigue
/// escalando 1 s, 2 s, 5 s... El arreglo sólo lo reinicia al entrar en <c>LISTEN</c>; esta prueba pasa antes y después y protege que no se apague.</summary>
public sealed class MessagingEventsListenerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FailuresBeforeListeningKeepEscalating()
    {
        var port = FreePort();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:QepDatabase"] = $"Host=127.0.0.1;Port={port};Database=qep;Username=qep;Password=qep;Timeout=2",
            })
            .Build();
        var logger = new DelayLogger();
        using var listener = new MessagingEventsListener(configuration, Array.Empty<IMessagingEventSink>(), logger);

        await listener.StartAsync(Ct);
        var first = await logger.NextDelayAsync(Ct);
        var second = await logger.NextDelayAsync(Ct);
        await listener.StopAsync(Ct);

        Assert.Equal(TimeSpan.FromSeconds(1), first);
        Assert.Equal(TimeSpan.FromSeconds(2), second);
    }

    // Un puerto que acaba de estar libre: nada escucha ahí, así que abrir la conexión falla de inmediato.
    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private sealed class DelayLogger : ILogger<MessagingEventsListener>
    {
        private readonly System.Threading.Channels.Channel<TimeSpan> _delays = System.Threading.Channels.Channel.CreateUnbounded<TimeSpan>();

        public async Task<TimeSpan> NextDelayAsync(CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            return await _delays.Reader.ReadAsync(timeout.Token);
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning && state is IReadOnlyList<KeyValuePair<string, object?>> values
                && values.FirstOrDefault(pair => pair.Key == "Delay").Value is TimeSpan delay)
            {
                _delays.Writer.TryWrite(delay);
            }
        }
    }
}
