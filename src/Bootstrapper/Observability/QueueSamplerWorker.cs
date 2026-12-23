using Bootstrapper.Valkey;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bootstrapper.Observability;

/// <summary>
/// Observabilidad fase 2: cada 15 s lee las colas (<see cref="QueueNames.All"/>) y se las pasa a <see cref="QueueGauges"/>.
/// Lee una por una, nunca en paralelo, y cada una en su propio scope: <see cref="QueueMetricsSource"/> usa la conexión del
/// <c>MessagingDbContext</c> del scope, y una lectura que falla a medias (tope de 5 s, conexión caída) no puede dejar rota la conexión
/// de la siguiente. Una cola que falla se loguea y se salta: su lectura vieja caduca sola a los 60 s y las demás siguen.
///
/// Con varios pods sólo muestrea el líder (<see cref="QueueSamplerLeadership"/>, spec 2026-11-13 D-7): la vuelta que no
/// lidera se salta entera. Con el área de timbres apagada o Valkey caído, todos lideran, como antes. <c>internal</c> porque
/// el líder es un tipo interno de Bootstrapper; sólo lo registra <c>AddQepPlatform</c>.
/// </summary>
internal sealed partial class QueueSamplerWorker(
    IServiceScopeFactory scopeFactory,
    QueueGauges gauges,
    WebhookArrivalGauge arrivalGauge,
    QueueSamplerLeadership leadership,
    ILogger<QueueSamplerWorker> logger) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    /// <summary>El nombre con que se loguea una falla al leer la hora del último webhook (no es una cola).</summary>
    internal const string WebhookArrivalReading = "webhook_arrival";

    // Sólo el nombre de la cola y el tipo de la excepción: el mensaje de Npgsql puede traer SQL o el host.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Queue sampling failed for {Queue}: {ExceptionType}.")]
    private static partial void LogReadFailed(ILogger logger, string queue, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The queue sampling round failed: {ExceptionType}; the next round retries.")]
    private static partial void LogRoundFailed(ILogger logger, string exceptionType);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop). Una excepción de la elección del líder ya no sale de ExecuteAsync (con el
    // comportamiento por defecto de .NET detenía el host): se registra, sólo con su tipo, y la vuelta siguiente reintenta.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(nameof(QueueSamplerWorker), Interval),
            RunOnceAsync,
            exception => LogRoundFailed(logger, exception.GetType().Name),
            stoppingToken);

    /// <summary>Una vuelta del bucle: muestrea sólo si este pod lidera. Internal para las pruebas.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        if (await leadership.TryLeadAsync(cancellationToken))
        {
            await SampleAsync(cancellationToken);
        }
    }

    /// <summary>Una vuelta: internal para las pruebas, sin el ciclo de por medio. No lanza por una cola que falla.</summary>
    internal async Task SampleAsync(CancellationToken cancellationToken)
    {
        foreach (var queue in QueueNames.All)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var source = scope.ServiceProvider.GetRequiredService<IQueueMetricsSource>();
                gauges.Record(await source.ReadAsync(queue, cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogReadFailed(logger, queue, exception.GetType().Name);
            }
        }

        // Spec 2026-11-16: la hora del último webhook de Meta va en la misma vuelta (y con el mismo líder); su falla no tumba las colas.
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var arrivals = scope.ServiceProvider.GetRequiredService<IWebhookArrivalSource>();
            arrivalGauge.Record(await arrivals.ReadLastReceivedAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogReadFailed(logger, WebhookArrivalReading, exception.GetType().Name);
        }
    }
}
