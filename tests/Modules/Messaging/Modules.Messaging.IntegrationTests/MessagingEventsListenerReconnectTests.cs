using System.Threading.Channels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Modules.Messaging.Application;
using Modules.Messaging.Infrastructure.Realtime;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-12-11 CA-3: una conexión que ya llegó a <c>LISTEN</c> y se cae reconecta siempre con el primer escalón (1 s), sin
/// importar cuántas caídas hubo antes en la vida del pod. Sin host: el listener se arma a mano contra la base del pool.</summary>
public sealed class MessagingEventsListenerReconnectTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AConnectionDropAfterListeningReconnectsFromTheFirstDelay()
    {
        await using var lease = await RentAsync();
        var applicationName = $"messaging-listener-{Guid.CreateVersion7()}";
        var connectionString = new NpgsqlConnectionStringBuilder(lease.Database.GetConnectionString()) { ApplicationName = applicationName }
            .ConnectionString;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:QepDatabase"] = connectionString })
            .Build();
        var logger = new ListenerLogger();
        using var listener = new MessagingEventsListener(configuration, Array.Empty<IMessagingEventSink>(), logger);
        var delays = new List<TimeSpan>();

        await listener.StartAsync(Ct);
        try
        {
            for (var drop = 0; drop < 3; drop++)
            {
                await logger.NextAsync(isListening: true, Ct);
                // Mata la conexión del listener (la que lleva este application_name); la conexión que ejecuta esta consulta se excluye
                // con pid <> pg_backend_pid(). Para el listener es una caída de red.
                await ExecuteAsync(
                    connectionString,
                    "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = @name AND datname = current_database() AND pid <> pg_backend_pid()",
                    ("name", applicationName));
                delays.Add(await logger.NextDisconnectDelayAsync(Ct));
            }
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None);
        }

        Assert.All(delays, delay => Assert.Equal(TimeSpan.FromSeconds(1), delay));
    }

    /// <summary>Entradas en orden: «escuchando» (Information) y las caídas (Warning con su <c>Delay</c>).</summary>
    private sealed class ListenerLogger : ILogger<MessagingEventsListener>
    {
        private readonly Channel<(bool Listening, TimeSpan? Delay)> _entries = Channel.CreateUnbounded<(bool, TimeSpan?)>();

        public async Task NextAsync(bool isListening, CancellationToken cancellationToken)
        {
            while (true)
            {
                var entry = await ReadAsync(cancellationToken);
                if (entry.Listening == isListening)
                {
                    return;
                }
            }
        }

        public async Task<TimeSpan> NextDisconnectDelayAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                var entry = await ReadAsync(cancellationToken);
                if (entry.Delay is { } delay)
                {
                    return delay;
                }
            }
        }

        private async Task<(bool Listening, TimeSpan? Delay)> ReadAsync(CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            return await _entries.Reader.ReadAsync(timeout.Token);
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Information)
            {
                _entries.Writer.TryWrite((true, null));
            }
            else if (logLevel == LogLevel.Warning && state is IReadOnlyList<KeyValuePair<string, object?>> values
                && values.FirstOrDefault(pair => pair.Key == "Delay").Value is TimeSpan delay)
            {
                _entries.Writer.TryWrite((false, delay));
            }
        }
    }
}
