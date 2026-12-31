using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// Las sentencias del inbox que antes copiaba cada módulo (spec 2026-12-12): el reclamo de un mensaje del outbox por un consumidor, la
/// espera de reintento y la marca condicional de terminado. Corren sobre el <c>DbContext</c> del propio módulo y sobre la tabla a la que
/// su modelo mapea <typeparamref name="TInbox"/> (<see cref="InboxTable"/>); consumidor, id, instantes e intervalos van siempre como
/// parámetros.
/// </summary>
/// <remarks>
/// Cada sentencia es una sola, sin transacción explícita salvo la marca y <see cref="FinishUnclaimedAsync{TInbox}"/> (la de quien llama): el
/// reclamo se commitea solo, así que el intento queda contado aunque la unidad de trabajo del mensaje falle. La PK <c>(consumer, message_id)</c>
/// da un solo ganador sin candados de fila ni <c>SKIP LOCKED</c>. <see cref="FairBatch{TInbox}"/> no reclama nada: sólo arma el lote.
/// </remarks>
public static class InboxClaims
{
    /// <summary>
    /// Cuánto dura el reclamo número <paramref name="attempt"/> en la curva: <c>curve[min(attempt, largo) - 1]</c>. Del último en adelante,
    /// el último. Una curva de un solo elemento es un lease fijo.
    /// </summary>
    public static TimeSpan LeaseFor(IReadOnlyList<TimeSpan> curve, int attempt)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (curve.Count == 0)
        {
            throw new ArgumentException("The retry curve needs at least one lease.", nameof(curve));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        return curve[Math.Min(attempt, curve.Count) - 1];
    }

    /// <summary>
    /// El reclamo de un mensaje. El INSERT gana si no hay fila; el <c>ON CONFLICT</c> sólo actualiza (y sólo entonces devuelve algo) si
    /// la fila existente no está procesada y su reclamo venció. En cualquier otro caso no devuelve nada: otra réplica lo tiene, o ya se
    /// terminó. El reclamo número n dura <c>leases[n - 1]</c>, y desde el último en adelante, el último.
    /// </summary>
    /// <returns>Los intentos contando éste, o <c>null</c> si el mensaje no se pudo reclamar.</returns>
    public static async Task<int?> TryClaimAsync<TInbox>(
        DbContext dbContext,
        string consumer,
        Guid messageId,
        DateTimeOffset now,
        IReadOnlyList<TimeSpan> leases,
        CancellationToken cancellationToken)
        where TInbox : class, IInboxEntry
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(leases);
        if (leases.Count == 0)
        {
            throw new ArgumentException("The retry curve needs at least one lease.", nameof(leases));
        }

        // Un arreglo interval[] de Postgres, que indexa desde 1: el reclamo n usa leases[n].
        var leaseArray = leases.ToArray();
        var sql = Sql(
            InboxTable.Resolve<TInbox>(dbContext),
            """
            INSERT INTO {table} AS inbox (consumer, message_id, claimed_until, attempts)
            VALUES ({0}, {1}, {2} + ({3})[1], 1)
            ON CONFLICT (consumer, message_id) DO UPDATE
                SET claimed_until = {2} + ({3})[LEAST(inbox.attempts + 1, cardinality({3}))],
                    attempts = inbox.attempts + 1
                WHERE inbox.processed_at IS NULL
                  AND inbox.claimed_until < {2}
            RETURNING attempts AS "Value"
            """,
            consumer,
            messageId,
            now,
            leaseArray);
        var attempts = await dbContext.Database
            .SqlQuery<int>(sql)
            // Sin FirstOrDefaultAsync: componer sobre el SQL lo envolvería en un SELECT, y Postgres lo rechaza para un
            // INSERT ... RETURNING.
            .ToListAsync(cancellationToken);

        return attempts.Count == 1 ? attempts[0] : null;
    }

    /// <summary>Tras un fallo (o un «todavía no»), el mensaje vuelve cuando pase <paramref name="delay"/> (la curva de reintento), no cuando
    /// venza el reclamo largo. No toca un mensaje ya terminado.</summary>
    /// <returns>Las filas movidas: 1, o 0 si el mensaje ya estaba terminado.</returns>
    public static Task<int> ScheduleRetryAsync<TInbox>(
        DbContext dbContext,
        string consumer,
        Guid messageId,
        DateTimeOffset now,
        TimeSpan delay,
        CancellationToken cancellationToken)
        where TInbox : class, IInboxEntry
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        var sql = Sql(
            InboxTable.Resolve<TInbox>(dbContext),
            """
            UPDATE {table} SET claimed_until = {0} + {1}
            WHERE consumer = {2} AND message_id = {3} AND processed_at IS NULL
            """,
            now,
            delay,
            consumer,
            messageId);
        return dbContext.Database.ExecuteSqlAsync(sql, cancellationToken);
    }

    /// <summary>Alarga el reclamo número <paramref name="attempt"/> hasta <paramref name="now"/> más <paramref name="lease"/>, para un
    /// mensaje cuyo trabajo dura más que un reclamo. No toca uno terminado ni uno que otro reclamó después (otro número de intento).</summary>
    /// <returns><c>false</c> si no movió la fila: el mensaje ya no es de quien llama.</returns>
    public static async Task<bool> RenewAsync<TInbox>(
        DbContext dbContext,
        string consumer,
        Guid messageId,
        int attempt,
        DateTimeOffset now,
        TimeSpan lease,
        CancellationToken cancellationToken)
        where TInbox : class, IInboxEntry
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        var sql = Sql(
            InboxTable.Resolve<TInbox>(dbContext),
            """
            UPDATE {table} SET claimed_until = {0} + {1}
            WHERE consumer = {2} AND message_id = {3} AND processed_at IS NULL AND attempts = {4}
            """,
            now,
            lease,
            consumer,
            messageId,
            attempt);
        return await dbContext.Database.ExecuteSqlAsync(sql, cancellationToken) == 1;
    }

    /// <summary>Marca terminado el mensaje <b>sólo si nadie lo terminó antes</b>, dentro de la transacción de quien llama. Devuelve
    /// <c>false</c> si otra réplica ya lo confirmó: quien llama debe deshacer su transacción entera.</summary>
    public static async Task<bool> TryMarkProcessedAsync<TInbox>(
        DbContext dbContext, string consumer, Guid messageId, DateTimeOffset now, CancellationToken cancellationToken)
        where TInbox : class, IInboxEntry
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        var sql = Sql(
            InboxTable.Resolve<TInbox>(dbContext),
            """
            UPDATE {table} SET processed_at = {0}
            WHERE consumer = {1} AND message_id = {2} AND processed_at IS NULL
            """,
            now,
            consumer,
            messageId);
        return await dbContext.Database.ExecuteSqlAsync(sql, cancellationToken) == 1;
    }

    /// <summary>
    /// Deja terminados, sin reclamarlos, los mensajes de <paramref name="messageIds"/> que este consumidor no tiene en el inbox, dentro
    /// de la transacción de quien llama. Uno con fila (reclamado, esperando reintento o terminado) no se toca. Inserta ordenado por id,
    /// así dos réplicas toman los candados en el mismo orden.
    /// </summary>
    /// <returns>Los que quedaron terminados con esta llamada.</returns>
    public static Task<int> FinishUnclaimedAsync<TInbox>(
        DbContext dbContext,
        string consumer,
        IReadOnlyList<Guid> messageIds,
        DateTimeOffset now,
        CancellationToken cancellationToken)
        where TInbox : class, IInboxEntry
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(messageIds);
        var sql = Sql(
            InboxTable.Resolve<TInbox>(dbContext),
            """
            INSERT INTO {table} (consumer, message_id, processed_at, claimed_until, attempts)
            SELECT {0}, id, {1}, {1}, 0 FROM unnest({2}) AS id ORDER BY id
            ON CONFLICT (consumer, message_id) DO NOTHING
            """,
            consumer,
            now,
            messageIds.ToArray());
        return dbContext.Database.ExecuteSqlAsync(sql, cancellationToken);
    }

    /// <summary>
    /// El lote repartido entre los <c>correlation_id</c>: los mensajes de <paramref name="eventNames"/> que este consumidor puede
    /// reclamar (sin fila en el inbox, o sin terminar y con el reclamo vencido), primero el más viejo de cada uno, después el segundo de
    /// cada uno. No hay tope por <c>correlation_id</c>: uno solo llena el lote. Devuelve filas del outbox, para
    /// <c>FromSql</c> sin componer nada encima.
    /// <para>Cada pasada numera y ordena todos los pendientes del evento antes de tomar <paramref name="take"/>. Se acepta porque hoy lo
    /// usa un solo consumidor, y evitarlo pide un índice por <c>correlation_id</c> sobre el outbox que comparten todos los módulos.</para>
    /// </summary>
    public static FormattableString FairBatch<TInbox>(
        DbContext dbContext, string consumer, IReadOnlyList<string> eventNames, DateTimeOffset now, int take)
        where TInbox : class, IInboxEntry
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(eventNames);
        return Sql(
            InboxTable.Resolve<TInbox>(dbContext),
            """
            SELECT ranked.*
            FROM (
                SELECT o.*, row_number() OVER (PARTITION BY o.correlation_id ORDER BY o.occurred_at, o.id) AS place
                FROM platform.outbox_messages o
                WHERE o.event_name = ANY({0})
                  AND NOT EXISTS (
                      SELECT 1 FROM {table} i
                      WHERE i.consumer = {1} AND i.message_id = o.id
                        AND (i.processed_at IS NOT NULL OR i.claimed_until >= {2}))
            ) ranked
            ORDER BY ranked.place, ranked.occurred_at, ranked.id
            LIMIT {3}
            """,
            eventNames.ToArray(),
            consumer,
            now,
            take);
    }

    // Sólo el identificador delimitado, que sale del modelo de EF, se escribe en el texto; todo lo demás son los argumentos del
    // FormattableString, que EF convierte en parámetros. Las llaves del identificador se escapan para que no se lean como un argumento.
    private static FormattableString Sql(string table, string template, params object[] arguments) =>
        FormattableStringFactory.Create(template.Replace("{table}", table.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), StringComparison.Ordinal), arguments);
}
