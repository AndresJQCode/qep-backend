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
/// <para>
/// Spec 2026-12-01 §5.1 (S2): cada pasada corre un segundo paso, el cierre automático de los turnos vencidos (<see cref="ShiftCloseSweep"/> lista
/// sin candados y <see cref="ShiftCloser"/> cierra cada uno bajo el candado del operario, revalidando), y duerme hasta el <b>menor</b> de los dos
/// próximos vencimientos. Es el mismo agregado (la fila de disponibilidad), la misma cola y la misma red: un tercer hosted en esa cola sería
/// otro oyente que despierta en cada timbre para lo mismo. El nombre queda corto a propósito; renombrarlo tocaría la entrada de
/// <c>MultiReplicaInventory</c> y las pruebas sin ganar nada. El cierre no depende de la presencia, así que no exige
/// <c>Valkey:Areas:Presence</c>, y con <see cref="WmsShiftOptions.AutoCloseEnabled"/> apagado no hace nada.
/// </para>
/// </summary>
internal sealed partial class OperatorSignalSweeper(
    IQueueDoorbell doorbell,
    IServiceScopeFactory scopeFactory,
    IOptions<WmsWorkerOptions> options,
    ILogger<OperatorSignalSweeper> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Wms operator signal sweep failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms could not close the shift {ShiftId} of member {MemberId} in tenant {TenantId}; it is retried on the next pass.")]
    private static partial void LogShiftCloseFailed(ILogger logger, Guid shiftId, Guid memberId, Guid tenantId, Exception exception);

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

    /// <summary>Una pasada, lote por lote (un scope por lote: nada queda rastreado de uno a otro), hasta que un lote no viene lleno; después,
    /// el cierre de turnos. Devuelve cuánto falta para lo siguiente que vence (señal o cierre de turno), o <c>null</c> si no hay nada.</summary>
    public async Task<TimeSpan?> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        int swept;
        do
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            swept = await scope.ServiceProvider.GetRequiredService<OperatorSignalSweep>().SweepBatchAsync(now, cancellationToken);
        }
        while (swept == OperatorSignalSweep.BatchSize);

        TimeSpan? signalDue;
        await using (var reading = scopeFactory.CreateAsyncScope())
        {
            signalDue = await reading.ServiceProvider.GetRequiredService<OperatorSignalSweep>().NextDueAsync(now, cancellationToken);
        }

        var shiftDue = await CloseDueShiftsAsync(now, cancellationToken);
        return (signalDue, shiftDue) switch
        {
            ({ } signal, { } shift) => signal < shift ? signal : shift,
            ({ } signal, null) => signal,
            (null, var shift) => shift,
        };
    }

    // Spec 2026-12-01 §5.3: lista sin candados y cierra cada turno en su propio scope (su propia transacción). Un cierre que falla se loguea
    // y se reintenta en la pasada siguiente, sin frenar a los demás. Sigue mientras el lote venga lleno y haya cerrado algo: lo que la
    // revalidación saca (una extensión, otra réplica que ya lo cerró) no vuelve a salir en la lista de este mismo instante.
    private async Task<TimeSpan?> CloseDueShiftsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<DueOperatorShift> due;
        int closed;
        var stuck = false;
        do
        {
            await using (var listing = scopeFactory.CreateAsyncScope())
            {
                due = await listing.ServiceProvider.GetRequiredService<ShiftCloseSweep>().ListDueAsync(now, cancellationToken);
            }

            closed = 0;
            foreach (var shift in due)
            {
                try
                {
                    await using var applying = scopeFactory.CreateAsyncScope();
                    if (await applying.ServiceProvider.GetRequiredService<ShiftCloser>().CloseAsync(shift, now, cancellationToken))
                    {
                        closed++;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogShiftCloseFailed(logger, shift.ShiftId, shift.MemberId, shift.TenantId, exception);
                }
            }

            stuck |= closed < due.Count;
        }
        while (due.Count == ShiftCloseSweep.BatchSize && closed > 0);

        // Lo que no se cerró sigue vencido: sin el piso, el vencimiento sería cero y el bucle giraría sin esperar.
        await using var reading = scopeFactory.CreateAsyncScope();
        return ShiftCloseSweep.Pace(await reading.ServiceProvider.GetRequiredService<ShiftCloseSweep>().NextDueAsync(now, cancellationToken), stuck);
    }
}
