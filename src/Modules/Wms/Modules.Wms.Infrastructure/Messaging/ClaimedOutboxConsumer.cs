using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Infrastructure.Persistence;
using Npgsql;

namespace Modules.Wms.Infrastructure.Messaging;

/// <summary>
/// El consumidor de inventario, propio de Wms (spec 2026-12-12 §2), con el orden que pide el inventario básico (spec §5.2): armar el
/// lote, reclamar cada mensaje, procesarlo en su propio scope y no dejar que una falla corte el lote.
/// </summary>
/// <remarks>
/// <para><b>Lote.</b> Los mensajes de sus eventos posteriores a la marca de arranque, sin fila terminada en el inbox ni reclamo
/// vigente, ordenados por (<c>OccurredAt</c>, <c>version</c> del payload, <c>Id</c>). Sólo entra un mensaje si no hay otro <b>más
/// viejo del mismo documento</b> (misma <c>correlation_id</c>) sin procesar, y dentro de un documento manda la <b>versión</b>
/// (<c>version</c>, <c>OccurredAt</c>, <c>Id</c>): un reloj atrasado no puede dejar la versión 5 detrás de la 6. Un reintento o un
/// lease vencido no puede invertir <c>prepared</c> y <c>edited</c>. Documentos distintos avanzan en el mismo lote.</para>
/// <para><b>Reclamo.</b> <see cref="InboxClaims"/> antes de procesar, con un lease fijo (<see cref="ClaimLease"/>): una sentencia que
/// se commitea sola y suma el intento. Nunca se abandona un mensaje.</para>
/// <para><b>Un scope por mensaje.</b> Con su propio <see cref="WmsDbContext"/>: lo que dejó rastreado un mensaje que falla muere con
/// su scope.</para>
/// </remarks>
internal sealed class ClaimedOutboxConsumer(
    IServiceScopeFactory scopeFactory,
    string consumer,
    IReadOnlyList<string> eventNames,
    IReadOnlyList<TimeSpan> leases)
{
    public const int BatchSize = 20;

    /// <summary>Cuánto dura un reclamo mientras el mensaje se procesa: más que cualquier transacción normal (que puede aprovisionar una
    /// bodega). Es distinto de la espera de reintento tras un fallo, que fija <c>leases</c> (<see cref="InventoryRetryCurve"/>).</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(2);

    // La curva del reclamo, de un solo elemento: todo intento dura lo mismo.
    private static readonly TimeSpan[] ClaimLeaseCurve = [ClaimLease];

    // La versión del payload como número; un payload sin ella (o con otra cosa) cuenta como 0 y no tumba la consulta del lote.
    private static string VersionOf(string alias) =>
        $"CASE WHEN {alias}.payload->>'version' ~ '^[0-9]+$' AND length({alias}.payload->>'version') <= 18 "
        + $"THEN ({alias}.payload->>'version')::bigint ELSE 0 END";

    /// <summary>La consulta del lote (parámetros <c>@names</c>, <c>@startAt</c>, <c>@now</c> y <c>@consumer</c>). Pública para que una prueba
    /// lea su plan: el candado por documento («hay uno más viejo sin procesar») usa <c>IX_outbox_messages_correlation_occurred</c>.</summary>
    internal static readonly string BatchSql = BuildBatchSql();

    public IReadOnlyList<TimeSpan> Leases => leases;

    public async Task<bool> ProcessBatchAsync(
        DateTimeOffset startAt,
        Func<ClaimedMessage, CancellationToken, Task> process,
        Func<Exception, OutboxRow, int?, CancellationToken, Task> onFailure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(onFailure);
        List<OutboxRow> pending;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            pending = await ReadBatchAsync(dbContext, startAt, now, cancellationToken);
        }

        var processed = 0;
        foreach (var record in pending)
        {
            await using var recordScope = scopeFactory.CreateAsyncScope();
            var services = recordScope.ServiceProvider;
            int? attempts = null;
            try
            {
                var dbContext = services.GetRequiredService<WmsDbContext>();
                var now = services.GetRequiredService<IClock>().UtcNow;
                attempts = await InboxClaims.TryClaimAsync<WmsInboxMessage>(
                    dbContext, consumer, record.Id, now, ClaimLeaseCurve, cancellationToken);
                if (attempts is null)
                {
                    // Otra réplica lo tiene, o ya se terminó desde que se armó el lote.
                    continue;
                }

                await process(new ClaimedMessage(services, dbContext, record, now, attempts.Value), cancellationToken);
                processed++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // El intento ya quedó contado en el reclamo: el mensaje vuelve tras la espera de la curva. Si ni siquiera eso se puede
                // escribir, queda el reclamo (2 minutos). Pasado el último intento no hay espera: quien llama detiene el mensaje.
                if (attempts is { } attempt && attempt <= leases.Count)
                {
                    await ScheduleRetryAsync(record, attempt, cancellationToken);
                }

                await onFailure(exception, record, attempts, cancellationToken);
            }
        }

        // Hay más si algo avanzó: el siguiente mensaje de un documento sólo entra al lote cuando el anterior se procesó. Un lote donde
        // todo falló no repite de inmediato: el reintento espera su reclamo.
        return processed > 0;
    }

    /// <summary>Marca como terminada la fila que dejó el reclamo, dentro de la transacción de quien llama y <b>sólo si sigue sin
    /// terminar</b>. Si otra réplica ya lo terminó (el reclamo de ésta venció a mitad de camino) lanza, y la transacción entera
    /// (reservas, asientos y estado) se deshace: un mensaje no cuenta dos veces.</summary>
    public async Task MarkProcessedAsync(ClaimedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!await InboxClaims.TryMarkProcessedAsync<WmsInboxMessage>(
                message.DbContext, consumer, message.Record.Id, message.Now, cancellationToken))
        {
            throw new InvalidOperationException($"Inventory message '{message.Record.Id}' was already processed by another replica.");
        }
    }

    private async Task ScheduleRetryAsync(OutboxRow record, int attempt, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            var delay = leases[attempt - 1];
            await InboxClaims.ScheduleRetryAsync<WmsInboxMessage>(dbContext, consumer, record.Id, now, delay, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Queda el reclamo largo: más lento, pero nunca se pierde el mensaje.
        }
    }

    private static string BuildBatchSql()
    {
        var rowVersion = VersionOf("o");
        var olderVersion = VersionOf("p");
        return $"""
            SELECT o.id AS "Id", o.event_name AS "EventName", o.payload::text AS "PayloadJson",
                   o.correlation_id AS "CorrelationId", o.occurred_at AS "OccurredAt"
            FROM platform.outbox_messages AS o
            WHERE o.event_name = ANY(@names)
              AND o.occurred_at >= @startAt
              AND NOT EXISTS (
                  SELECT 1 FROM wms.inbox_messages AS i
                  WHERE i.consumer = @consumer AND i.message_id = o.id
                    AND (i.processed_at IS NOT NULL OR i.claimed_until >= @now))
              AND NOT EXISTS (
                  SELECT 1 FROM platform.outbox_messages AS p
                  WHERE p.correlation_id = o.correlation_id
                    AND p.event_name = ANY(@names)
                    AND p.occurred_at >= @startAt
                    AND ({olderVersion}, p.occurred_at, p.id) < ({rowVersion}, o.occurred_at, o.id)
                    AND NOT EXISTS (
                        SELECT 1 FROM wms.inbox_messages AS pi
                        WHERE pi.consumer = @consumer AND pi.message_id = p.id AND pi.processed_at IS NOT NULL))
            ORDER BY o.occurred_at, {rowVersion}, o.id
            LIMIT {BatchSize}
            """;
    }

    private async Task<List<OutboxRow>> ReadBatchAsync(
        WmsDbContext dbContext, DateTimeOffset startAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        return await dbContext.Database
            .SqlQueryRaw<OutboxRow>(
                BatchSql,
                new NpgsqlParameter<string[]>("names", [.. eventNames]),
                new NpgsqlParameter<DateTimeOffset>("startAt", startAt.ToUniversalTime()),
                new NpgsqlParameter<DateTimeOffset>("now", now.ToUniversalTime()),
                new NpgsqlParameter<string>("consumer", consumer))
            .ToListAsync(cancellationToken);
    }
}

/// <summary>Lo que el consumidor lee de un mensaje del outbox.</summary>
internal sealed record OutboxRow(Guid Id, string EventName, string PayloadJson, string CorrelationId, DateTimeOffset OccurredAt);

/// <summary>Un mensaje ya reclamado, con el scope en el que se procesa, el instante del reclamo y los intentos contando éste.</summary>
internal sealed record ClaimedMessage(
    IServiceProvider Services, WmsDbContext DbContext, OutboxRow Record, DateTimeOffset Now, int Attempts);
