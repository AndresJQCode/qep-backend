using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace BuildingBlocks.Infrastructure;

/// <summary>
/// Una entidad que guarda una referencia suelta (sin FK) a la fila que protege un <see cref="ReferenceLock"/>.
/// <paramref name="Priority"/> decide qué <paramref name="NotFoundCode"/> sale cuando la misma fila aparece en dos fuentes del
/// mismo guardado: gana la de prioridad más alta. <paramref name="ReferenceProperty"/> y <paramref name="TenantProperty"/> son
/// nombres de propiedad del modelo de EF.
/// </summary>
public sealed record ReferenceSource(
    Type Entity,
    string ReferenceProperty,
    string NotFoundCode,
    int Priority = 0,
    string TenantProperty = "TenantId");

/// <summary>Una fila a la que el guardado pendiente escribe una referencia, con el código de error si ya no existe.</summary>
public sealed record ReferenceToHold(Guid TenantId, Guid Id, string NotFoundCode);

/// <summary>
/// Candado de Postgres (advisory, de transacción) que serializa el borrado de una fila contra quien le escribe una referencia.
/// Quien escribe la referencia lo toma <see cref="Shared"/>; quien borra la fila, <see cref="Exclusive"/>. Cada fila protegida
/// declara el suyo con su clave y su consulta de existencia (<see cref="CustomerReferenceLock"/>,
/// <see cref="SupplierReferenceLock"/>).
///
/// Las consultas son <see cref="FormattableString"/> (BCL): cada módulo las ejecuta con su propio contexto
/// (<c>ExecuteSql</c> / <c>SqlQuery</c>), que las convierte en parámetros.
///
/// Orden obligatorio: primero el candado y después leer, en sentencias aparte. El escritor corre <see cref="Exists"/>
/// **dentro** de su transacción, ya con el candado compartido: si el borrado ganó la carrera, el escritor espera al candado, y
/// al despertar ve la fila ya confirmada como borrada. Leer antes del candado vería una fila que está por desaparecer.
///
/// Esa garantía vale sólo en READ COMMITTED (el nivel por defecto): en REPEATABLE READ o SERIALIZABLE la foto de la
/// transacción se toma en la primera sentencia, el SELECT del candado y antes de esperar, así que <see cref="Exists"/> seguiría
/// viendo la fila borrada. Por eso el escritor corre <see cref="Shared"/> y <see cref="Exists"/> en una transacción READ
/// COMMITTED, y <see cref="Exists"/> va como sentencia aparte, después del candado, nunca combinada con él.
/// </summary>
/// <param name="subject">Nombre en inglés de la fila protegida, para los mensajes de las excepciones.</param>
/// <param name="keyPrefix">Prefijo de la clave del candado. Cambiarlo deja de excluir a las réplicas con la versión anterior.</param>
/// <param name="exists">La consulta de existencia, con el nombre de tabla fijo y los ids como parámetros; columna <c>"Value"</c>.</param>
public sealed class ReferenceLock(string subject, string keyPrefix, Func<Guid, Guid, FormattableString> exists)
{
    public string KeyFor(Guid tenantId, Guid id) => $"{keyPrefix}:{tenantId:N}:{id:N}";

    public FormattableString Exclusive(Guid tenantId, Guid id)
    {
        var key = KeyFor(tenantId, id);
        return $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))";
    }

    public FormattableString Shared(Guid tenantId, Guid id)
    {
        var key = KeyFor(tenantId, id);
        return $"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))";
    }

    // Para SqlQuery<bool>: la columna se llama "Value".
    public FormattableString Exists(Guid tenantId, Guid id) => exists(tenantId, id);

    /// <summary>
    /// Toma el candado compartido y devuelve si la fila existe. Exige una transacción abierta (sin ella el candado se suelta
    /// al terminar su propia sentencia y no protege nada) y en READ COMMITTED: en REPEATABLE READ o SERIALIZABLE la foto se toma
    /// en la primera sentencia, antes de esperar el candado, y <see cref="Exists"/> seguiría viendo la fila que el borrado se llevó.
    /// </summary>
    public async Task<bool> HoldAsync(DatabaseFacade database, Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var transaction = database.CurrentTransaction
            ?? throw new InvalidOperationException($"The {subject} reference lock needs an open transaction.");
        var isolation = transaction.GetDbTransaction().IsolationLevel;
        if (isolation is not (IsolationLevel.ReadCommitted or IsolationLevel.Unspecified))
        {
            throw new InvalidOperationException(
                $"The {subject} reference lock needs a READ COMMITTED transaction; this one is {isolation}.");
        }

        await database.ExecuteSqlAsync(Shared(tenantId, id), cancellationToken);
        return await database.SqlQuery<bool>(Exists(tenantId, id)).SingleAsync(cancellationToken);
    }

    /// <summary>
    /// Las referencias distintas y no vacías de toda entidad de <paramref name="sources"/> nueva o con la referencia modificada,
    /// ordenadas por tenant e id para tomar los candados siempre en el mismo orden.
    /// </summary>
    public static IReadOnlyList<ReferenceToHold> Collect(ChangeTracker changeTracker, params ReferenceSource[] sources)
    {
        var found = new Dictionary<(Guid TenantId, Guid Id), ReferenceSource>();

        foreach (var entry in changeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            var source = Array.Find(sources, candidate => candidate.Entity.IsInstanceOfType(entry.Entity));
            if (source is null)
            {
                continue;
            }

            var reference = entry.Property(source.ReferenceProperty);
            if (entry.State == EntityState.Modified && !reference.IsModified)
            {
                continue;
            }

            // Guid? o Guid: sin referencia (null o Guid.Empty, como el pedido manual) no se apunta a nadie.
            if (reference.CurrentValue is not Guid id || id == Guid.Empty)
            {
                continue;
            }

            var key = ((Guid)entry.Property(source.TenantProperty).CurrentValue!, id);
            if (!found.TryGetValue(key, out var existing) || source.Priority > existing.Priority)
            {
                found[key] = source;
            }
        }

        return found
            .OrderBy(pair => pair.Key.TenantId)
            .ThenBy(pair => pair.Key.Id)
            .Select(pair => new ReferenceToHold(pair.Key.TenantId, pair.Key.Id, pair.Value.NotFoundCode))
            .ToList();
    }

    /// <summary>
    /// Guarda <paramref name="dbContext"/> sosteniendo el candado de cada referencia hasta el commit. Con transacción abierta los
    /// candados quedan en ella; sin ella se abre una aquí, porque la que abriría <c>SaveChanges</c> por su cuenta empieza después
    /// de los candados. Si una fila ya no existe, lanza lo que devuelva <paramref name="notFound"/> y no guarda nada.
    /// </summary>
    public async Task<int> SaveHoldingAsync(
        DbContext dbContext,
        IReadOnlyList<ReferenceToHold> references,
        Func<ReferenceToHold, Exception> notFound,
        CancellationToken cancellationToken)
    {
        if (references.Count == 0)
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }

        if (dbContext.Database.CurrentTransaction is not null)
        {
            await HoldAllAsync(dbContext.Database, references, notFound, cancellationToken);
            return await dbContext.SaveChangesAsync(cancellationToken);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await HoldAllAsync(dbContext.Database, references, notFound, cancellationToken);
        var saved = await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    private async Task HoldAllAsync(
        DatabaseFacade database,
        IReadOnlyList<ReferenceToHold> references,
        Func<ReferenceToHold, Exception> notFound,
        CancellationToken cancellationToken)
    {
        foreach (var reference in references)
        {
            if (!await HoldAsync(database, reference.TenantId, reference.Id, cancellationToken))
            {
                throw notFound(reference);
            }
        }
    }
}
