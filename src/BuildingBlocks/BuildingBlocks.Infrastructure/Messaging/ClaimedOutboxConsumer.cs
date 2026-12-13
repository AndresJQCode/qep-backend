using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// El consumidor de un lote del outbox de plataforma que antes copiaba cada módulo (spec 2026-12-12): armar el lote, reclamar cada
/// mensaje, procesarlo en su propio scope y no dejar que una falla corte el lote. Genérico sobre el <c>DbContext</c> del módulo
/// (<typeparamref name="TContext"/>), su entidad de inbox (<typeparamref name="TInbox"/>) y su proyección del outbox
/// (<typeparamref name="TRecord"/>); lo que distingue a un consumidor de otro va en <see cref="ClaimedOutboxOptions"/>.
/// </summary>
/// <remarks>
/// <para><b>Lote.</b> Los mensajes de sus eventos sin fila en el inbox, o reclamados y sin terminar con el reclamo vencido, en orden de
/// llegada. Uno que espera su reintento no entra, así que no le quita lugar a otro. Son <see cref="BatchSize"/> por pasada;
/// <see cref="ProcessBatchAsync"/> devuelve <c>true</c> si el lote vino lleno (puede haber más).</para>
/// <para><b>Reclamo.</b> <see cref="InboxClaims.TryClaimAsync{TInbox}"/> antes de procesar: una sentencia que se commitea sola y suma el
/// intento. Cuánto dura y qué pasa tras una falla lo decide <see cref="ClaimedOutboxOptions.Mode"/>. Nunca se abandona un mensaje.</para>
/// <para><b>Un scope por mensaje.</b> Con su propio <typeparamref name="TContext"/>: lo que dejó rastreado un mensaje que falla muere
/// con su scope.</para>
/// </remarks>
public sealed class ClaimedOutboxConsumer<TContext, TInbox, TRecord>(IServiceScopeFactory scopeFactory, ClaimedOutboxOptions options)
    where TContext : DbContext
    where TInbox : class, IInboxEntry
    where TRecord : class, IOutboxEntry
{
    public const int BatchSize = 20;

    /// <summary>La curva de reintento.</summary>
    public IReadOnlyList<TimeSpan> Leases => options.RetryCurve;

    /// <summary>Cuánto dura (o espera tras una falla) el reclamo número <paramref name="attempt"/>: <see cref="InboxClaims.LeaseFor"/>.</summary>
    public TimeSpan LeaseFor(int attempt) => InboxClaims.LeaseFor(options.RetryCurve, attempt);

    /// <summary>Una pasada: reclama un lote y procesa cada mensaje con <paramref name="process"/>.</summary>
    /// <param name="process">Lo que el módulo hace con un mensaje reclamado. Si lanza, el mensaje queda sin terminar y vuelve según el modo.</param>
    /// <param name="onFailure">Recibe la excepción, el registro y los intentos contando éste, o <c>null</c> si falló el reclamo mismo
    /// (nada se contó y el mensaje vuelve en el tick siguiente).</param>
    /// <returns><c>true</c> si el lote vino lleno.</returns>
    public async Task<bool> ProcessBatchAsync(
        Func<ClaimedMessage<TContext, TRecord>, CancellationToken, Task> process,
        Action<Exception, TRecord, int?> onFailure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(onFailure);
        var consumer = options.Consumer;
        var eventNames = options.EventNames;
        List<TRecord> pending;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<TContext>();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            pending = await dbContext.Set<TRecord>()
                .AsNoTracking()
                .Where(record => eventNames.Contains(record.EventName))
                .Where(record => !dbContext.Set<TInbox>().Any(entry =>
                    entry.Consumer == consumer
                    && entry.MessageId == record.Id
                    && (entry.ProcessedAt != null || entry.ClaimedUntil >= now)))
                .OrderBy(record => record.OccurredAt)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
        }

        foreach (var record in pending)
        {
            await using var recordScope = scopeFactory.CreateAsyncScope();
            var services = recordScope.ServiceProvider;
            int? attempts = null;
            try
            {
                var dbContext = services.GetRequiredService<TContext>();
                var now = services.GetRequiredService<IClock>().UtcNow;
                attempts = await InboxClaims.TryClaimAsync<TInbox>(
                    dbContext, consumer, record.Id, now, ClaimCurve(), cancellationToken);
                if (attempts is null)
                {
                    // Otra réplica lo tiene, o ya se terminó desde que se armó el lote.
                    continue;
                }

                await process(new ClaimedMessage<TContext, TRecord>(services, dbContext, record, now, attempts.Value), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // El intento ya quedó contado en el reclamo. En CurveLease el mensaje vuelve cuando ese reclamo venza; en FixedLease, tras
                // la espera de la curva y, si ni siquiera eso se puede escribir, cuando venza el reclamo largo.
                if (options.Mode == ClaimMode.FixedLease && attempts is { } attempt)
                {
                    await ScheduleRetryAsync(record.Id, attempt, cancellationToken);
                }

                onFailure(exception, record, attempts);
            }
        }

        return pending.Count == BatchSize;
    }

    /// <summary>
    /// Marca terminado el mensaje. En <see cref="ClaimMode.CurveLease"/> es la entidad rastreada con <c>ProcessedAt = ahora</c>, sin guardar:
    /// quien llama la guarda en la misma transacción que su efecto, así que un mensaje procesado nunca queda sin marcar. En
    /// <see cref="ClaimMode.FixedLease"/> es condicional y va dentro de la transacción de quien llama, sobre
    /// <c>message.DbContext</c>: sin ella lanza <see cref="InvalidOperationException"/> antes de escribir (la marca se commitearía
    /// sola, aunque el efecto se deshaga). Si otra réplica ya lo terminó (el reclamo de ésta venció a mitad de camino) también lanza,
    /// y la transacción entera se deshace: un mensaje no cuenta dos veces.
    /// </summary>
    public async Task MarkProcessedAsync(ClaimedMessage<TContext, TRecord> message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var consumer = options.Consumer;
        var messageId = message.Record.Id;
        if (options.Mode == ClaimMode.CurveLease)
        {
            var entry = await message.DbContext.Set<TInbox>().SingleAsync(
                candidate => candidate.Consumer == consumer && candidate.MessageId == messageId, cancellationToken);
            entry.ProcessedAt = message.Now;
            return;
        }

        if (message.DbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "The fixed lease mark needs the caller's transaction: begin it on the message DbContext before marking.");
        }

        if (!await InboxClaims.TryMarkProcessedAsync<TInbox>(message.DbContext, consumer, messageId, message.Now, cancellationToken))
        {
            throw new InvalidOperationException($"Outbox message '{messageId}' was already processed by another replica.");
        }
    }

    /// <summary>Un «todavía no» sin excepción: el mensaje vuelve tras la espera de la curva, como un fallo, no cuando venza el reclamo
    /// largo. Sólo en <see cref="ClaimMode.FixedLease"/>; en <see cref="ClaimMode.CurveLease"/> no tiene significado y lanza.</summary>
    public Task ScheduleRetryAsync(ClaimedMessage<TContext, TRecord> message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (options.Mode != ClaimMode.FixedLease)
        {
            throw new InvalidOperationException("Scheduling a retry only applies to the fixed lease mode.");
        }

        return ScheduleRetryAsync(message.Record.Id, message.Attempts, cancellationToken);
    }

    // En FixedLease el reclamo dura el lease fijo; en CurveLease, lo que dice la curva para el intento.
    private IReadOnlyList<TimeSpan> ClaimCurve() =>
        options.Mode == ClaimMode.FixedLease ? [options.ClaimLease] : options.RetryCurve;

    private async Task ScheduleRetryAsync(Guid messageId, int attempt, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<TContext>();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            await InboxClaims.ScheduleRetryAsync<TInbox>(
                dbContext, options.Consumer, messageId, now, LeaseFor(attempt), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Queda el reclamo largo: más lento, pero nunca se pierde el mensaje.
        }
    }
}
