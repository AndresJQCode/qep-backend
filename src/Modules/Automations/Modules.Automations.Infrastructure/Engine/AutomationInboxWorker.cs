using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Automations.Application;
using Modules.Automations.Application.Engine;
using Modules.Automations.Application.Http;
using Modules.Automations.Infrastructure.Options;

namespace Modules.Automations.Infrastructure.Engine;

/// <summary>
/// Spec 2026-10-21 §5.2: vacía <c>messaging.automation_inbox</c>. Reclama un lote en un scope y procesa cada fila en el suyo con
/// <see cref="RunProcessor"/>, como <c>MediaCopyWorker</c> (Mensajería). Varias réplicas pueden correrlo a la vez: el reclamo da un solo
/// ganador por fila y sólo la más vieja pendiente de cada conversación, y el lock por conversación de la unidad serializa el resto.
/// Aparte, cada <c>AbandonSweepMinutes</c>, barre las corridas abandonadas (D-M13), purga el inbox procesado (P2-R7) y las llamadas
/// del bloque HTTP pasada su retención (D-H6); y cada <c>SimulationSweepMinutes</c>, borra las simulaciones vencidas (D-S1). Cada barrido va
/// en su propio bucle para que uno largo no frene las respuestas del bot.
/// </summary>
internal sealed partial class AutomationInboxWorker(
    IQueueDoorbell doorbell,
    IServiceScopeFactory scopeFactory,
    IOptions<AutomationsWorkerOptions> options,
    ILogger<AutomationInboxWorker> logger) : BackgroundService
{
    /// <summary>Filas por <c>DELETE</c> de las purgas (inbox y <c>http_calls</c>), como <c>WebhookPurgeWorker.BatchSize</c>.</summary>
    internal const int PurgeBatchSize = 1000;

    [LoggerMessage(Level = LogLevel.Error, Message = "Automation inbox tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    // Sin texto del mensaje ni datos del cliente: sólo ids. La fila queda para su reintento por lease.
    [LoggerMessage(Level = LogLevel.Error, Message = "Automation unit for inbox row {MessageId} of tenant {TenantId} threw on attempt {Attempts}; it is retried when its lease expires.")]
    private static partial void LogUnitFailed(ILogger logger, Exception exception, Guid tenantId, Guid messageId, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Automations sweep failed; it runs again on the next interval.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Abandoning run {RunId} of tenant {TenantId} failed; the next sweep tries again.")]
    private static partial void LogAbandonFailed(ILogger logger, Exception exception, Guid tenantId, Guid runId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Automations sweep step {Step} failed; the other steps still run and this one runs again on the next interval.")]
    private static partial void LogSweepStepFailed(ILogger logger, Exception exception, string step);

    [LoggerMessage(Level = LogLevel.Information, Message = "Automations sweep abandoned {Abandoned} runs, purged {Purged} processed inbox rows older than {Days} days and {PurgedCalls} HTTP block calls older than {CallDays} days and {PurgedUnits} run units older than {UnitDays} days.")]
    private static partial void LogSwept(ILogger logger, int abandoned, int purged, int days, int purgedCalls, int callDays, int purgedUnits, int unitDays);

    [LoggerMessage(Level = LogLevel.Information, Message = "Automations sweep deleted {Deleted} expired simulations.")]
    private static partial void LogSimulationsSwept(ILogger logger, int deleted);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(
            PollAsync(stoppingToken),
            EveryIntervalAsync("AbandonSweep", options.Value.AbandonSweepMinutes, SweepAsync, stoppingToken),
            EveryIntervalAsync("SimulationSweep", options.Value.SimulationSweepMinutes, SweepSimulationsAsync, stoppingToken));

    /// <summary>
    /// Spec 2026-11-13 (Valkey), D-7: espera el timbre de <c>automation</c> hasta su red de seguridad (15 s); con el área apagada o
    /// Valkey caído, <c>InboxPollSeconds</c> como antes. Un lote lleno repite sin esperar: puede haber más filas.
    /// </summary>
    private async Task PollAsync(CancellationToken stoppingToken)
    {
        using var listener = doorbell.Listen(DoorbellQueues.Automation);
        await DoorbellPolling.RunAsync(
            listener,
            TimeSpan.FromSeconds(Math.Max(1, options.Value.InboxPollSeconds)),
            DoorbellQueues.SafetyNet(DoorbellQueues.Automation),
            async _ =>
            {
                try
                {
                    return await DrainAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogTickFailed(logger, exception);
                    return false;
                }
            },
            stoppingToken);
    }

    /// <summary>El primer barrido espera un intervalo: una corrida abandonada ya esperó 24 h (una simulación vencida, 2 h) y no hay apuro al
    /// arrancar, y las réplicas que arrancan juntas en un despliegue no barren todas a la vez.</summary>
    /// <remarks>Card 594: the loop is the shared one (<see cref="PeriodicLoop"/>), with a metric label per sweep. This project does not
    /// reference <c>BuildingBlocks.Infrastructure</c>, so the time is still read from a scope of its own here.</remarks>
    private Task EveryIntervalAsync(string sweepName, int minutes, Func<DateTimeOffset, CancellationToken, Task> sweep, CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterInterval($"{nameof(AutomationInboxWorker)}.{sweepName}", TimeSpan.FromMinutes(Math.Max(1, minutes))),
            async cancellationToken =>
            {
                DateTimeOffset now;
                await using (var scope = scopeFactory.CreateAsyncScope())
                {
                    now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
                }

                await sweep(now, cancellationToken);
            },
            exception => LogSweepFailed(logger, exception),
            stoppingToken);

    /// <summary>Un barrido con la hora <paramref name="now"/>: abandona lo que espera hace más de 24 h, purga el inbox procesado y las
    /// filas de <c>http_calls</c> pasada su retención. Cada paso en su propio intento: uno que falla (se registra) no deja sin correr a los
    /// otros. Internal para las pruebas.</summary>
    internal async Task SweepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var abandoned = await StepAsync("abandon", () => AbandonAsync(now, cancellationToken), cancellationToken);
        var days = Math.Max(1, options.Value.InboxRetentionDays);
        var purged = await StepAsync("inbox_purge", () => PurgeAsync(
            (provider, batch) => provider.GetRequiredService<IAutomationInboundQueue>().PurgeProcessedBeforeAsync(now.AddDays(-days), batch, cancellationToken)),
            cancellationToken);
        var callDays = Math.Max(1, options.Value.HttpCallRetentionDays);
        var purgedCalls = await StepAsync("http_calls_purge", () => PurgeAsync(
            (provider, batch) => provider.GetRequiredService<IHttpCallLog>().PurgeBeforeAsync(now.AddDays(-callDays), batch, cancellationToken)),
            cancellationToken);
        // Spec 2026-10-25 D-E7: el detalle por bloque dura 3 días; la corrida y su traza se quedan.
        var unitDays = Math.Max(1, options.Value.RunDetailRetentionDays);
        var purgedUnits = await StepAsync("run_units_purge", () => PurgeAsync(
            (provider, batch) => provider.GetRequiredService<IRunUnitRepository>().PurgeBeforeAsync(now.AddDays(-unitDays), batch, cancellationToken)),
            cancellationToken);
        LogSwept(logger, abandoned, purged, days, purgedCalls, callDays, purgedUnits, unitDays);
    }

    /// <summary>D-S1: borra las simulaciones vencidas (<c>expires_at</c> ya pasó: 2 h sin mensajes). Internal para las pruebas.</summary>
    internal async Task SweepSimulationsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<ISimulationRepository>().DeleteExpiredAsync(now, cancellationToken);
        LogSimulationsSwept(logger, deleted);
    }

    /// <summary>Un paso del barrido; si falla, cuenta cero y el barrido sigue con el siguiente.</summary>
    private async Task<int> StepAsync(string step, Func<Task<int>> run, CancellationToken cancellationToken)
    {
        try
        {
            return await run();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogSweepStepFailed(logger, exception, step);
            return 0;
        }
    }

    /// <summary>
    /// D-M13. Cada candidata en su scope y su unidad: el tracker de una no arrastra a la siguiente, y la que falla (se registra) no frena a
    /// las demás. Sigue por lotes mientras un lote llega lleno y abandonó algo; una que falla siempre vuelve a salir en el lote siguiente,
    /// y sin la segunda condición el barrido no terminaría.
    /// </summary>
    private async Task<int> AbandonAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var total = 0;
        IReadOnlyList<AbandonedRun> candidates;
        int abandoned;
        do
        {
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                candidates = await scope.ServiceProvider.GetRequiredService<RunProcessor>().FindAbandonedAsync(now, cancellationToken);
            }

            abandoned = 0;
            foreach (var candidate in candidates)
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                try
                {
                    if (await scope.ServiceProvider.GetRequiredService<RunProcessor>().AbandonAsync(candidate, now, cancellationToken))
                    {
                        abandoned++;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogAbandonFailed(logger, exception, candidate.TenantId, candidate.RunId);
                }
            }

            total += abandoned;
        }
        while (candidates.Count == RunProcessor.AbandonBatchSize && abandoned > 0);

        return total;
    }

    /// <summary>P2-R7 y D-H6: lote por lote, cada uno en su scope, hasta que uno sale incompleto, como <c>WebhookPurgeWorker.DrainAsync</c>.</summary>
    private async Task<int> PurgeAsync(Func<IServiceProvider, int, Task<int>> purgeBatch)
    {
        var total = 0;
        int deleted;
        do
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            deleted = await purgeBatch(scope.ServiceProvider, PurgeBatchSize);
            total += deleted;
        }
        while (deleted == PurgeBatchSize);

        return total;
    }

    /// <summary>
    /// Una pasada: hasta <c>InboxBatchSize</c> filas. Ruling P2-R24: se reclaman de a una, justo antes de procesarla, para que cada unidad
    /// empiece con su lease entero (30 s el primer intento). Reclamadas en lote, la vigésima esperaría a las diecinueve de antes con su lease
    /// corriendo, y otra réplica podría volver a tomarla a mitad de su unidad. Internal para las pruebas. Devuelve <c>true</c> si llenó el
    /// lote (puede haber más filas y el bucle repite sin esperar).
    /// </summary>
    internal async Task<bool> DrainAsync(CancellationToken cancellationToken)
    {
        var batchSize = Math.Max(1, options.Value.InboxBatchSize);
        for (var processed = 0; processed < batchSize; processed++)
        {
            // Un scope por fila: el tracker de Automations y la transacción de la unidad no se comparten entre conversaciones.
            await using var scope = scopeFactory.CreateAsyncScope();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            var claimed = await scope.ServiceProvider.GetRequiredService<IAutomationInboundQueue>().ClaimAsync(now, 1, cancellationToken);
            if (claimed.Count == 0)
            {
                return false;
            }

            var item = claimed[0];
            try
            {
                await scope.ServiceProvider.GetRequiredService<RunProcessor>().ProcessAsync(item, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogUnitFailed(logger, exception, item.TenantId, item.MessageId, item.Attempts);
            }
        }

        return true;
    }
}
