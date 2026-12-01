using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Workers;

/// <summary>
/// Spec 2026-11-30 §6.3 (R3): el barrido de «Sin señal». Es trabajo interno del servidor, no consulta de un cliente: no hay polling ni latido
/// HTTP de la app. Espera en la cola <see cref="DoorbellQueues.WmsAssignment"/> (la que el motor de R4 timbra) con su red de seguridad, o el
/// próximo vencimiento conocido si es antes (<c>min(signal_seen_at) + umbral</c>), y sin timbres cada
/// <see cref="WmsWorkerOptions.OperatorSignalSweepSeconds"/>. Cada lote toma sus filas con <c>FOR UPDATE SKIP LOCKED</c>: dos réplicas se las
/// reparten y ninguna marca dos veces.
/// </summary>
internal sealed partial class OperatorSignalSweeper(
    IQueueDoorbell doorbell,
    IServiceScopeFactory scopeFactory,
    IOptions<WmsWorkerOptions> options,
    ILogger<OperatorSignalSweeper> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Wms operator signal sweep failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(options.Value.WorkerStartupSeconds), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        using var listener = doorbell.Listen(DoorbellQueues.WmsAssignment);
        await DoorbellPolling.RunAsync(
            listener,
            TimeSpan.FromSeconds(options.Value.OperatorSignalSweepSeconds),
            DoorbellQueues.SafetyNet(DoorbellQueues.WmsAssignment),
            async token =>
            {
                try
                {
                    // El reloj es scoped en el composition root: se resuelve por pasada.
                    await using var scope = scopeFactory.CreateAsyncScope();
                    return await RunOnceAsync(scope.ServiceProvider.GetRequiredService<IClock>().UtcNow, token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogTickFailed(logger, exception);
                    return null;
                }
            },
            stoppingToken);
    }

    /// <summary>Una pasada, lote por lote (un scope por lote: nada queda rastreado de uno a otro), hasta que un lote no viene lleno. Devuelve
    /// cuánto falta para la siguiente que vence, o <c>null</c> si no hay nadie en turno con señal.</summary>
    public async Task<TimeSpan?> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        int swept;
        do
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            swept = await scope.ServiceProvider.GetRequiredService<OperatorSignalSweep>().SweepBatchAsync(now, cancellationToken);
        }
        while (swept == OperatorSignalSweep.BatchSize);

        await using var reading = scopeFactory.CreateAsyncScope();
        return await reading.ServiceProvider.GetRequiredService<OperatorSignalSweep>().NextDueAsync(now, cancellationToken);
    }
}
