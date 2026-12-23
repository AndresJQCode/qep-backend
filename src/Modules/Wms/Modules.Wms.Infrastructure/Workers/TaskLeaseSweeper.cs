using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Workers;

/// <summary>
/// El barrido de reclamos (spec 2026-11-26 §6.7, y 2026-12-01 §4.2 desde que la app no late): renueva el de los conectados y devuelve al pool
/// (o a su asignado) las tareas en curso de los demás con el lease vencido. Cada lote (<see cref="TaskLeaseSweep"/>) es una transacción que toma
/// las filas con <c>FOR UPDATE SKIP LOCKED</c>, así que dos réplicas se reparten las tareas y ninguna vence dos veces. «Conectado» con más de
/// una réplica exige <c>Valkey:Areas:Presence</c>: sin ella pregunta la presencia de su pod y vencería el reclamo de un operario conectado a
/// otro.
/// </summary>
internal sealed partial class TaskLeaseSweeper(
    IServiceScopeFactory scopeFactory,
    IOptions<WmsWorkerOptions> options,
    ILogger<TaskLeaseSweeper> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Wms task lease sweep failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterDelay(nameof(TaskLeaseSweeper), TimeSpan.FromSeconds(options.Value.WorkerStartupSeconds), TimeSpan.FromSeconds(options.Value.TaskLeaseSweepSeconds)),
            async token =>
            {
                // El reloj es scoped en el composition root: se resuelve por pasada, no en el constructor del singleton.
                await using var scope = scopeFactory.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider.GetRequiredService<IClock>().UtcNow, token);
            },
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada a la hora <paramref name="now"/>, lote por lote por keyset, hasta que un lote no viene lleno: las filas que no
    /// cambian volverían en cada lote y un «mientras venza algo» no terminaría. Un scope por lote: nada queda rastreado de uno a otro; si
    /// algo falla, la transacción se deshace y las tareas siguen ahí para la pasada siguiente. Devuelve cuántas tareas venció.</summary>
    public async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var total = 0;
        RenewableTaskLease? after = null;
        TaskLeaseBatch batch;
        do
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            batch = await scope.ServiceProvider.GetRequiredService<TaskLeaseSweep>().SweepBatchAsync(now, after, cancellationToken);
            total += batch.Expired;
            after = batch.Last;
        }
        while (batch.Locked == TaskLeaseSweep.BatchSize);

        return total;
    }
}
