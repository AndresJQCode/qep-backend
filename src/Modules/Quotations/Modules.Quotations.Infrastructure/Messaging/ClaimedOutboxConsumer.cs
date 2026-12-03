using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// Spec WMS T7 §5.6 (D-25): copia de <c>ClaimedOutboxConsumer</c> de Compras (ningún módulo referencia la infraestructura de otro; la sexta
/// copia la acepta el spec, como el pre-flight de mayorista fase 3 aceptó la quinta): armar el lote, reclamar cada mensaje, procesarlo en su
/// propio scope y no dejar que una falla corte el lote.
/// </summary>
/// <remarks>
/// <para><b>Lote.</b> Los mensajes de sus eventos sin fila en el inbox, o reclamados y sin terminar con el reclamo vencido, en
/// orden de llegada. Uno que espera su reintento no entra, así que no le quita lugar a otro.</para>
/// <para><b>Reclamo.</b> <see cref="QuotationsInboxClaims"/> antes de procesar: una sentencia que se commitea sola y suma el
/// intento. Mientras se procesa dura <see cref="ClaimLease"/> (2 minutos: más que cualquier transacción normal), y es distinto de la
/// espera de reintento tras un fallo, que fija <c>leases</c> (n-ésimo intento, <c>leases[n - 1]</c>, y desde el último en adelante, el
/// último). Marcar terminado es condicional: si el reclamo venció a mitad de camino y otra réplica terminó el mensaje, lanza y la
/// transacción entera se deshace. Nunca se abandona un mensaje: un evento perdido dejaría un pedido empacado sin preparar.</para>
/// <para><b>Un scope por mensaje.</b> Con su propio <see cref="QuotationsDbContext"/>: lo que dejó rastreado un mensaje que falla
/// muere con su scope.</para>
/// </remarks>
internal sealed class ClaimedOutboxConsumer(
    IServiceScopeFactory scopeFactory,
    string consumer,
    IReadOnlyList<string> eventNames,
    IReadOnlyList<TimeSpan> leases)
{
    public const int BatchSize = 20;

    /// <summary>Cuánto dura un reclamo mientras el mensaje se procesa. Es distinto de la espera de reintento (<c>leases</c>).</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(2);

    public IReadOnlyList<TimeSpan> Leases => leases;

    public async Task<bool> ProcessBatchAsync(
        Func<ClaimedMessage, CancellationToken, Task> process,
        Action<Exception, QuotationsOutboxMessage, int?> onFailure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(onFailure);
        List<QuotationsOutboxMessage> pending;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            pending = await dbContext.Outbox
                .AsNoTracking()
                .Where(record => eventNames.Contains(record.EventName))
                .Where(record => !dbContext.Inbox.Any(entry =>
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
                var dbContext = services.GetRequiredService<QuotationsDbContext>();
                var now = services.GetRequiredService<IClock>().UtcNow;
                attempts = await QuotationsInboxClaims.TryClaimAsync(dbContext, consumer, record.Id, now, ClaimLease, cancellationToken);
                if (attempts is null)
                {
                    // Otra réplica lo tiene, o ya se terminó desde que se armó el lote.
                    continue;
                }

                await process(new ClaimedMessage(services, dbContext, record, now, attempts.Value), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // El intento ya quedó contado en el reclamo: el mensaje vuelve tras la espera de la curva, siempre. Si ni siquiera eso se
                // puede escribir, queda el reclamo largo.
                if (attempts is { } attempt)
                {
                    await ScheduleRetryAsync(record.Id, attempt, cancellationToken);
                }

                onFailure(exception, record, attempts);
            }
        }

        return pending.Count == BatchSize;
    }

    /// <summary>Marca como terminada la fila que dejó el reclamo, dentro de la transacción de quien llama y <b>sólo si sigue sin
    /// terminar</b>. Si otra réplica ya lo terminó (el reclamo de ésta venció a mitad de camino) lanza, y la transacción entera (efecto,
    /// evento de salida y auditoría) se deshace: un mensaje no cuenta dos veces.</summary>
    public async Task MarkProcessedAsync(ClaimedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!await QuotationsInboxClaims.TryMarkProcessedAsync(message.DbContext, consumer, message.Record.Id, message.Now, cancellationToken))
        {
            throw new InvalidOperationException($"Outbox message '{message.Record.Id}' was already processed by another replica.");
        }
    }

    /// <summary>Un «todavía no» sin excepción: el mensaje vuelve tras la espera de la curva, como un fallo,
    /// no cuando venza el reclamo largo.</summary>
    public Task ScheduleRetryAsync(ClaimedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return ScheduleRetryAsync(message.Record.Id, message.Attempts, cancellationToken);
    }

    private async Task ScheduleRetryAsync(Guid messageId, int attempt, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            var delay = leases[Math.Min(attempt, leases.Count) - 1];
            await QuotationsInboxClaims.ScheduleRetryAsync(dbContext, consumer, messageId, now, delay, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Queda el reclamo largo: más lento, pero nunca se pierde el mensaje.
        }
    }
}

/// <summary>Un mensaje ya reclamado, con el scope en el que se procesa, el instante del reclamo y los intentos contando éste.</summary>
internal sealed record ClaimedMessage(
    IServiceProvider Services, QuotationsDbContext DbContext, QuotationsOutboxMessage Record, DateTimeOffset Now, int Attempts);
