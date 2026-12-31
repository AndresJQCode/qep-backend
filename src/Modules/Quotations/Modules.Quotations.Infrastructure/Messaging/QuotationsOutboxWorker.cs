using BuildingBlocks.Application;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Modules.Quotations.Infrastructure.Messaging;

// El bucle de los consumidores de Quotations: espera el timbre del outbox hasta la red de seguridad; con Valkey caído, cada
// 10 s. Sólo el apagado del host lo detiene; un tick fallido se registra y el siguiente reintenta. Cuál falló lo dice la
// categoría del logger.
internal abstract partial class QuotationsOutboxWorker(IQueueDoorbell doorbell, ILogger logger) : BackgroundService
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotations outbox worker tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    /// <summary><c>true</c> si quedó trabajo y conviene otro tick enseguida.</summary>
    protected abstract Task<bool> ProcessBatchAsync(CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var listener = doorbell.Listen(DoorbellQueues.Outbox);
        await DoorbellPolling.RunAsync(
            listener,
            PollInterval,
            DoorbellQueues.SafetyNet(DoorbellQueues.Outbox),
            async _ =>
            {
                try
                {
                    return await ProcessBatchAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogTickFailed(logger, exception);
                }

                return false;
            },
            stoppingToken);
    }
}
