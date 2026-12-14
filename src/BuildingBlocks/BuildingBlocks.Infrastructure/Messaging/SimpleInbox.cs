using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// El inbox simple: el consumidor que no reclama. Decide «ya procesado» y, al terminar, agrega la fila ya terminada al
/// <c>DbContext</c> del módulo para que la guarde el mismo <c>SaveChanges</c> de su efecto. La tabla sale del modelo de EF
/// (<c>Set&lt;TInbox&gt;()</c>), y antes de la primera operación se valida que la entidad esté mapeada y que su clave sea
/// <c>(Consumer, MessageId)</c>; si no, lanza <see cref="InvalidOperationException"/> nombrando la entidad.
/// </summary>
/// <remarks>
/// «Procesado» es la existencia de la fila de ese consumidor, sin mirar <c>processed_at</c>: en el inbox simple toda fila nace
/// terminada. Si la tabla la comparte un consumidor que sí reclama (<see cref="InboxClaims"/>), el nombre del consumidor separa las
/// filas de cada uno.
/// </remarks>
public static class SimpleInbox
{
    /// <summary>
    /// El anti-join del lote: deja de <paramref name="records"/> los mensajes sin fila de <paramref name="consumer"/>. Compone sobre la
    /// consulta de quien llama (su filtro, su orden, su <c>Take</c>, su <c>AsNoTracking</c>) sin cambiarla.
    /// </summary>
    public static IQueryable<TRecord> ExcludeProcessed<TInbox, TRecord>(
        IQueryable<TRecord> records, DbContext dbContext, string consumer)
        where TInbox : class, ISimpleInboxEntry<TInbox>
        where TRecord : class, IOutboxEntry
    {
        InboxTable.FindKeyedEntity<TInbox>(dbContext);
        return records.Where(record => !dbContext.Set<TInbox>().Any(
            entry => entry.Consumer == consumer && entry.MessageId == record.Id));
    }

    /// <summary>Si ya hay fila de <paramref name="consumer"/> para el mensaje.</summary>
    public static Task<bool> IsProcessedAsync<TInbox>(
        DbContext dbContext, string consumer, Guid messageId, CancellationToken cancellationToken)
        where TInbox : class, ISimpleInboxEntry<TInbox>
    {
        InboxTable.FindKeyedEntity<TInbox>(dbContext);
        return dbContext.Set<TInbox>().AnyAsync(
            entry => entry.Consumer == consumer && entry.MessageId == messageId, cancellationToken);
    }

    /// <summary>
    /// Agrega la fila ya terminada, <b>sin guardar</b>: quien llama la guarda con el <c>SaveChanges</c> de su efecto, así que la marca y
    /// el efecto quedan en la misma transacción. Si otra réplica ya la guardó, ese <c>SaveChanges</c> choca con la clave.
    /// </summary>
    public static void MarkProcessed<TInbox>(DbContext dbContext, string consumer, Guid messageId, DateTimeOffset processedAt)
        where TInbox : class, ISimpleInboxEntry<TInbox>
    {
        InboxTable.FindKeyedEntity<TInbox>(dbContext);
        dbContext.Set<TInbox>().Add(TInbox.Processed(consumer, messageId, processedAt));
    }
}
