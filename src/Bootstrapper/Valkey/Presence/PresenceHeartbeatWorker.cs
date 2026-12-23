using BuildingBlocks.Application;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Messaging.Application;
using StackExchange.Redis;

namespace Bootstrapper.Valkey.Presence;

/// <summary>
/// El latido de la presencia compartida (spec 2026-11-13, D-2): cada 30 s toma la foto local del pod y, en un solo batch,
/// por cada tenant con alguien conectado acá manda el <c>ZADD</c> de todos sus miembros con la hora actual, renueva el
/// <c>EXPIRE</c> y recorta con <c>ZREMRANGEBYSCORE</c> a quien no latió dentro de la ventana, para que el set no crezca. Es lo
/// que devuelve a un miembro que otro pod quitó mientras seguía conectado acá, y lo que corrige una escritura de
/// <see cref="ValkeyMessagingPresence"/> que se perdió. Sólo se registra con <c>Valkey:Areas:Presence</c> prendido.
/// </summary>
internal sealed partial class PresenceHeartbeatWorker(
    MessagingPresence local, ValkeyGateway gateway, TimeProvider time, ILogger<PresenceHeartbeatWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The presence heartbeat failed; it runs again on the next interval.")]
    private static partial void LogBeatFailed(ILogger logger, Exception exception);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop), con el mismo TimeProvider. Un fallo que escapa del gateway se registra y el
    // latido siguiente corre, en vez de salir de ExecuteAsync.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterInterval(nameof(PresenceHeartbeatWorker), ValkeyPresence.HeartbeatInterval),
            BeatAsync,
            exception => LogBeatFailed(logger, exception),
            stoppingToken,
            time);

    /// <summary>Un latido: internal para las pruebas, sin el ciclo de por medio. Un fallo lo cuenta el gateway.</summary>
    internal async Task BeatAsync(CancellationToken cancellationToken)
    {
        var snapshot = local.Snapshot();
        if (snapshot.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var score = ValkeyPresence.ScoreOf(now);
        var cutoff = ValkeyPresence.CutoffOf(now);
        await gateway.TryAsync(
            ValkeyArea.Presence,
            async database =>
            {
                var batch = database.CreateBatch();
                var pending = new List<Task>(snapshot.Count * 3);
                foreach (var (tenantId, memberIds) in snapshot)
                {
                    var key = ValkeyKeys.Presence(tenantId);
                    var entries = memberIds.Select(memberId => new SortedSetEntry(memberId.ToString("D"), score)).ToArray();
                    pending.Add(batch.SortedSetAddAsync(key, entries));
                    pending.Add(batch.KeyExpireAsync(key, ValkeyPresence.KeyTtl));
                    pending.Add(batch.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, cutoff, Exclude.Stop));
                }

                batch.Execute();
                await Task.WhenAll(pending).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }
}
