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

/// <summary>
/// Como <see cref="ReferenceSource"/>, pero la referencia vive en una entidad dependiente (<c>OwnsOne</c> / <c>OwnsMany</c>), que no
/// tiene <c>TenantId</c> propio. <paramref name="Owner"/> es la entidad raíz y <paramref name="Path"/> los nombres de navegación
/// que bajan de ella hasta la dependiente (una colección o una referencia en cada paso, por ejemplo
/// <c>["Currencies", "BillingAccount"]</c>); <paramref name="TenantProperty"/> es la propiedad del tenant en la raíz. Como en
/// <see cref="ReferenceSource"/>, sólo cuenta una dependiente nueva o con la referencia modificada.
/// </summary>
public sealed record OwnedReferenceSource(
    Type Owner,
    IReadOnlyList<string> Path,
    string ReferenceProperty,
    string NotFoundCode,
    int Priority = 0,
    string TenantProperty = "TenantId");

/// <summary>Una fila a la que el guardado pendiente escribe una referencia, con el código de error si ya no existe.</summary>
public sealed record ReferenceToHold(Guid TenantId, Guid Id, string NotFoundCode);

/// <summary>
/// Las referencias de un protocolo en un mismo guardado, con lo que lanza si una fila ya no existe. Varios grupos se sostienen
/// juntos en <see cref="ReferenceLock.SaveHoldingAsync(DbContext, IReadOnlyList{ReferenceGroup}, CancellationToken)"/>.
/// </summary>
public sealed record ReferenceGroup(
    ReferenceLock Protocol, IReadOnlyList<ReferenceToHold> References, Func<ReferenceToHold, Exception> NotFound);

/// <summary>
/// Candado de Postgres (advisory, de transacción) que serializa el borrado de una fila contra quien le escribe una referencia.
/// Quien escribe la referencia lo toma <see cref="Shared"/>; quien borra la fila, <see cref="Exclusive"/>. Cada fila protegida
/// declara el suyo con su clave y su consulta de existencia (<see cref="CustomerReferenceLock"/>,
/// <see cref="SupplierReferenceLock"/>, <see cref="CompanyReferenceLock"/>, <see cref="IntegrationConnectionReferenceLock"/>).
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
    /// <summary>El prefijo de la clave: ordena los protocolos cuando un guardado sostiene varios.</summary>
    public string KeyPrefix => keyPrefix;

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
    public static IReadOnlyList<ReferenceToHold> Collect(ChangeTracker changeTracker, params ReferenceSource[] sources) =>
        Collect(changeTracker, sources, []);

    /// <summary>
    /// Como <see cref="Collect(ChangeTracker, ReferenceSource[])"/>, y además la referencia de cada entidad dependiente de
    /// <paramref name="ownedSources"/>: se baja desde la entrada de la raíz por el camino de navegaciones, y cuenta si la dependiente
    /// es nueva o tiene la referencia modificada. El tenant sale de la raíz, porque la dependiente no lo guarda.
    /// </summary>
    public static IReadOnlyList<ReferenceToHold> Collect(
        ChangeTracker changeTracker, IReadOnlyList<ReferenceSource> sources, IReadOnlyList<OwnedReferenceSource> ownedSources)
    {
        var found = new Dictionary<(Guid TenantId, Guid Id), (string NotFoundCode, int Priority)>();

        void Add(Guid tenantId, Guid id, string notFoundCode, int priority)
        {
            var key = (tenantId, id);
            if (!found.TryGetValue(key, out var existing) || priority > existing.Priority)
            {
                found[key] = (notFoundCode, priority);
            }
        }

        foreach (var entry in changeTracker.Entries())
        {
            var source = sources.FirstOrDefault(candidate => candidate.Entity.IsInstanceOfType(entry.Entity));
            if (source is not null && ReferenceValue(entry, source.ReferenceProperty) is { } id)
            {
                Add((Guid)entry.Property(source.TenantProperty).CurrentValue!, id, source.NotFoundCode, source.Priority);
            }

            foreach (var owned in ownedSources.Where(candidate => candidate.Owner.IsInstanceOfType(entry.Entity)))
            {
                var tenantId = (Guid)entry.Property(owned.TenantProperty).CurrentValue!;
                foreach (var dependent in Walk(entry, owned.Path, 0))
                {
                    if (ReferenceValue(dependent, owned.ReferenceProperty) is { } ownedId)
                    {
                        Add(tenantId, ownedId, owned.NotFoundCode, owned.Priority);
                    }
                }
            }
        }

        return found
            .OrderBy(pair => pair.Key.TenantId)
            .ThenBy(pair => pair.Key.Id)
            .Select(pair => new ReferenceToHold(pair.Key.TenantId, pair.Key.Id, pair.Value.NotFoundCode))
            .ToList();
    }

    // La referencia a sostener de una entrada: sólo si es nueva o la referencia cambió; Guid? o Guid, y sin referencia (null o
    // Guid.Empty, como el pedido manual) no se apunta a nadie.
    private static Guid? ReferenceValue(EntityEntry entry, string referenceProperty)
    {
        if (entry.State is not (EntityState.Added or EntityState.Modified))
        {
            return null;
        }

        var reference = entry.Property(referenceProperty);
        if (entry.State == EntityState.Modified && !reference.IsModified)
        {
            return null;
        }

        return reference.CurrentValue is Guid id && id != Guid.Empty ? id : null;
    }

    // Baja desde la raíz por las navegaciones del camino: una colección recorre cada elemento, una referencia su destino (si hay).
    private static IEnumerable<EntityEntry> Walk(EntityEntry from, IReadOnlyList<string> path, int index)
    {
        if (index == path.Count)
        {
            yield return from;
            yield break;
        }

        var navigation = from.Navigation(path[index]);
        if (navigation is CollectionEntry collection)
        {
            foreach (var item in collection.CurrentValue ?? Array.Empty<object>())
            {
                if (collection.FindEntry(item) is not { } itemEntry)
                {
                    continue;
                }

                foreach (var dependent in Walk(itemEntry, path, index + 1))
                {
                    yield return dependent;
                }
            }
        }
        else if (navigation is ReferenceEntry { TargetEntry: { } target })
        {
            foreach (var dependent in Walk(target, path, index + 1))
            {
                yield return dependent;
            }
        }
    }

    /// <summary>
    /// Guarda <paramref name="dbContext"/> sosteniendo el candado de cada referencia hasta el commit. Con transacción abierta los
    /// candados quedan en ella; sin ella se abre una aquí, porque la que abriría <c>SaveChanges</c> por su cuenta empieza después
    /// de los candados. Si una fila ya no existe, lanza lo que devuelva <paramref name="notFound"/> y no guarda nada.
    /// </summary>
    public Task<int> SaveHoldingAsync(
        DbContext dbContext,
        IReadOnlyList<ReferenceToHold> references,
        Func<ReferenceToHold, Exception> notFound,
        CancellationToken cancellationToken) =>
        SaveHoldingAsync(dbContext, [new ReferenceGroup(this, references, notFound)], cancellationToken);

    /// <summary>
    /// Lo mismo con las referencias de varios protocolos en un mismo guardado (por ejemplo, el cliente y la compañía de una
    /// cotización): todos los candados se sostienen en una sola transacción, en orden fijo por prefijo de clave, y se guarda una vez.
    /// Un grupo sin referencias no toma nada.
    /// </summary>
    public static async Task<int> SaveHoldingAsync(
        DbContext dbContext, IReadOnlyList<ReferenceGroup> groups, CancellationToken cancellationToken)
    {
        var held = groups
            .Where(group => group.References.Count > 0)
            .OrderBy(group => group.Protocol.KeyPrefix, StringComparer.Ordinal)
            .ToList();
        if (held.Count == 0)
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }

        if (dbContext.Database.CurrentTransaction is not null)
        {
            await HoldGroupsAsync(dbContext.Database, held, cancellationToken);
            return await dbContext.SaveChangesAsync(cancellationToken);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await HoldGroupsAsync(dbContext.Database, held, cancellationToken);
        var saved = await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    private static async Task HoldGroupsAsync(
        DatabaseFacade database, IReadOnlyList<ReferenceGroup> groups, CancellationToken cancellationToken)
    {
        foreach (var group in groups)
        {
            foreach (var reference in group.References)
            {
                if (!await group.Protocol.HoldAsync(database, reference.TenantId, reference.Id, cancellationToken))
                {
                    throw group.NotFound(reference);
                }
            }
        }
    }
}
