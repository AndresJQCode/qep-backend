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

    /// <summary>El mismo candado, pero <c>true</c> también si el cliente está inactivo
    /// (<see cref="CustomerReferenceLock.ExistenceOnly"/>). Sólo para Mensajería.</summary>
    public static Task<bool> HoldExistingAsync(
        DatabaseFacade database, Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        CustomerReferenceLock.ExistenceOnly.HoldAsync(database, tenantId, customerId, cancellationToken);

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
