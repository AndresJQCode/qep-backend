using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BuildingBlocks.Infrastructure;

/// <summary>
/// Una entidad que guarda una referencia suelta a <c>customers.customers</c> (sin FK). Es un <see cref="ReferenceSource"/> con
/// el nombre de la propiedad del cliente.
/// </summary>
public sealed record CustomerReferenceSource(
    Type Entity,
    string CustomerProperty,
    string NotFoundCode,
    int Priority = 0,
    string TenantProperty = "TenantId");

/// <summary>Un cliente al que el guardado pendiente escribe una referencia, con el código de error si ya no existe o está inactivo.</summary>
public sealed record CustomerReferenceToHold(Guid TenantId, Guid CustomerId, string NotFoundCode);

/// <summary>
/// El lado del escritor de <see cref="CustomerReferenceLock"/> para los módulos que referencian clientes (borrar clientes, spec
/// 2026-11-10, P1/P2). El protocolo vive en <see cref="ReferenceLock"/>; aquí sólo se nombra el cliente.
/// </summary>
public static class CustomerReferenceWrites
{
    /// <summary><see cref="ReferenceLock.HoldAsync"/> sobre un cliente: <c>false</c> si no existe o está inactivo.</summary>
    public static Task<bool> HoldAsync(
        DatabaseFacade database, Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        CustomerReferenceLock.Protocol.HoldAsync(database, tenantId, customerId, cancellationToken);

    /// <summary>
    /// Para Mensajería: sostiene al cliente que queda. Si <paramref name="customerId"/> existe sin fusionar (activo o desactivado a
    /// mano) lo sostiene y lo devuelve. Si lo fusionaron, suelta su candado (un solo candado de cliente a la vez: esperar el del que
    /// queda con el del fusionado en la mano abre un ciclo con el borrado y la fusión, que los piden en orden de id) y sostiene al
    /// que queda. <c>null</c> si no existe. Quien escribe usa el id devuelto, nunca el que pidió.
    /// <para>Sigue los saltos que haya: el que queda también pudo fusionarse mientras se esperaba su candado. Un fusionado no vuelve a
    /// quedar libre (ningún código pone <c>merged_into_id</c> en <c>NULL</c> y la fusión rechaza a un fusionado), así que volver a un id ya
    /// visto es un ciclo, que la aplicación no forma pero unos datos dañados a mano sí: se corta con
    /// <see cref="InvalidOperationException"/> en vez de dejar la transacción y la conexión abiertas para siempre.</para>
    /// </summary>
    public static async Task<Guid?> HoldSurvivorAsync(
        DatabaseFacade database, Guid tenantId, Guid customerId, CancellationToken cancellationToken)
    {
        var transaction = database.CurrentTransaction
            ?? throw new InvalidOperationException("The customer reference lock needs an open transaction.");
        var current = customerId;
        var visited = new HashSet<Guid> { current };
        while (true)
        {
            // El savepoint existe para soltar el candado: deshacer hasta él libera el advisory de transacción tomado después.
            await transaction.CreateSavepointAsync(SurvivorSavepoint, cancellationToken);
            if (await CustomerReferenceLock.NotMerged.HoldAsync(database, tenantId, current, cancellationToken))
            {
                await transaction.ReleaseSavepointAsync(SurvivorSavepoint, cancellationToken);
                return current;
            }

            // Todavía con el candado: la fusión que lo tomó ya confirmó, así que la fila se lee tal como quedó.
            var rows = await database.SqlQuery<Guid?>(CustomerReferenceLock.MergedInto(tenantId, current))
                .ToListAsync(cancellationToken);
            if (rows is not [{ } survivor])
            {
                await transaction.ReleaseSavepointAsync(SurvivorSavepoint, cancellationToken);
                return null;
            }

            if (!visited.Add(survivor))
            {
                throw new InvalidOperationException(
                    $"Customer '{survivor}' is part of a cycle of merges (merged_into_id) that started at customer '{customerId}'.");
            }

            await transaction.RollbackToSavepointAsync(SurvivorSavepoint, cancellationToken);
            await transaction.ReleaseSavepointAsync(SurvivorSavepoint, cancellationToken);
            current = survivor;
        }
    }

    private const string SurvivorSavepoint = "customer_reference_survivor";

    /// <summary><see cref="ReferenceLock.Collect"/> sobre referencias a clientes.</summary>
    public static IReadOnlyList<CustomerReferenceToHold> Collect(ChangeTracker changeTracker, params CustomerReferenceSource[] sources) =>
        ReferenceLock.Collect(
                changeTracker,
                Array.ConvertAll(sources, source => new ReferenceSource(
                    source.Entity, source.CustomerProperty, source.NotFoundCode, source.Priority, source.TenantProperty)))
            .Select(ToCustomer)
            .ToList();

    /// <summary><see cref="ReferenceLock.SaveHoldingAsync"/> sobre referencias a clientes.</summary>
    public static Task<int> SaveHoldingAsync(
        DbContext dbContext,
        IReadOnlyList<CustomerReferenceToHold> references,
        Func<CustomerReferenceToHold, Exception> notFound,
        CancellationToken cancellationToken) =>
        CustomerReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            references.Select(reference => new ReferenceToHold(reference.TenantId, reference.CustomerId, reference.NotFoundCode)).ToList(),
            reference => notFound(ToCustomer(reference)),
            cancellationToken);

    private static CustomerReferenceToHold ToCustomer(ReferenceToHold reference) =>
        new(reference.TenantId, reference.Id, reference.NotFoundCode);
}
