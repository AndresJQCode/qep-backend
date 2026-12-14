using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// La tabla del inbox de un módulo, resuelta desde el modelo de EF de su <c>DbContext</c> y no desde un literal: el nombre lo declara una
/// sola vez el módulo, en su <c>OnModelCreating</c>. Antes de la primera sentencia se valida que la entidad esté mapeada, que su clave
/// sea <c>(Consumer, MessageId)</c> y que las columnas se llamen como las escribe <see cref="InboxClaims"/> en SQL crudo; si no,
/// lanza <see cref="InvalidOperationException"/> nombrando la entidad y la columna.
/// </summary>
internal static class InboxTable
{
    private static readonly (string Property, string Column)[] Columns =
    [
        (nameof(IInboxEntry.Consumer), "consumer"),
        (nameof(IInboxEntry.MessageId), "message_id"),
        (nameof(IInboxEntry.ProcessedAt), "processed_at"),
        (nameof(IInboxEntry.ClaimedUntil), "claimed_until"),
        (nameof(IInboxEntry.Attempts), "attempts"),
    ];

    /// <summary>La entidad de inbox en el modelo, validada: mapeada a una tabla y con clave <c>(Consumer, MessageId)</c>. La usan
    /// también las operaciones de <see cref="SimpleInbox"/>, que no escriben SQL crudo y no dependen de los nombres de columna.</summary>
    public static IEntityType FindKeyedEntity<TInbox>(DbContext dbContext)
        where TInbox : class
    {
        var entity = dbContext.Model.FindEntityType(typeof(TInbox))
            ?? throw new InvalidOperationException(
                $"The inbox entity '{typeof(TInbox).Name}' is not mapped by '{dbContext.GetType().Name}'.");
        if (entity.GetTableName() is null)
        {
            throw new InvalidOperationException($"The inbox entity '{typeof(TInbox).Name}' is not mapped to a table.");
        }

        var key = entity.FindPrimaryKey()?.Properties.Select(property => property.Name).ToArray();
        if (key is null || !key.SequenceEqual([nameof(IInboxEntry.Consumer), nameof(IInboxEntry.MessageId)]))
        {
            throw new InvalidOperationException(
                $"The key of the inbox entity '{typeof(TInbox).Name}' must be ({nameof(IInboxEntry.Consumer)}, {nameof(IInboxEntry.MessageId)}).");
        }

        return entity;
    }

    /// <returns>El nombre de la tabla ya delimitado para Postgres (<c>"esquema"."tabla"</c>), listo para ir en una sentencia.</returns>
    public static string Resolve<TInbox>(DbContext dbContext)
        where TInbox : class, IInboxEntry
    {
        var entity = FindKeyedEntity<TInbox>(dbContext);
        var table = entity.GetTableName()!;
        var schema = entity.GetSchema();

        var storeObject = StoreObjectIdentifier.Table(table, schema);
        foreach (var (propertyName, expectedColumn) in Columns)
        {
            var actualColumn = entity.FindProperty(propertyName)?.GetColumnName(storeObject);
            if (actualColumn != expectedColumn)
            {
                throw new InvalidOperationException(
                    $"The inbox entity '{typeof(TInbox).Name}' maps '{propertyName}' to column '{actualColumn ?? "(none)"}'; the inbox claims need '{expectedColumn}'.");
            }
        }

        // Siempre entre comillas (el proveedor sólo las pone cuando hacen falta) y con las comillas internas duplicadas, que es el
        // escape de un identificador de Postgres: el nombre sale del modelo y aun así nunca se lee como otra cosa que un nombre.
        var quotedTable = Quote(table);
        return schema is null ? quotedTable : $"{Quote(schema)}.{quotedTable}";
    }

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
