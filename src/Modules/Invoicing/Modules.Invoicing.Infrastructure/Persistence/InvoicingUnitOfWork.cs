using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Npgsql;

namespace Modules.Invoicing.Infrastructure.Persistence;

/// <summary>
/// Guarda y traduce las violaciones de la base a los códigos del contrato. Se discrimina por el <b>nombre</b> del índice y no sólo por el
/// SqlState: 23505 dice que se violó algún índice único, no cuál. Traducido acá y no en Application, que no referencia Npgsql
/// (<c>InvoicingLayerTests</c>).
/// </summary>
internal sealed class InvoicingUnitOfWork(InvoicingDbContext dbContext) : IInvoicingUnitOfWork
{
    private const string TransactionRequired = "Saving a company assignment requires an open transaction (BeginTransactionAsync).";

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveHoldingReferencesAsync(cancellationToken);
        }
        catch (Exception exception) when (Translate(exception) is { } translated)
        {
            throw translated;
        }
    }

    public async Task<IInvoicingTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new InvoicingTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    public Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockOrderAsync requires an open transaction (BeginTransactionAsync).");
        }

        var key = InvoiceLock.Key(orderId);
        return dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({InvoiceLock.Namespace}, hashtext({key}))", cancellationToken);
    }

    public async Task LockAssignmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockAssignmentsAsync requires an open transaction (BeginTransactionAsync).");
        }

        // Siempre en el mismo orden: dos cambios con empresas cruzadas no se esperan el uno al otro.
        foreach (var companyId in companyIds.Distinct().Order())
        {
            await dbContext.Database.ExecuteSqlAsync(InvoicingAssignmentLock.Exclusive(tenantId, companyId), cancellationToken);
        }
    }

    public Task LockProjectChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockProjectChargeAsync requires an open transaction (BeginTransactionAsync).");
        }

        return dbContext.Database.ExecuteSqlAsync(ProjectChargeInvoiceLock.Exclusive(tenantId, chargeId), cancellationToken);
    }

    public Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("HoldCompanyAssignmentAsync requires an open transaction (BeginTransactionAsync).");
        }

        return dbContext.Database.ExecuteSqlAsync(InvoicingAssignmentLock.Shared(tenantId, companyId), cancellationToken);
    }

    // company_providers.company_id y connection_id son referencias sin llave foránea. Asignar un proveedor toma el compartido de la
    // empresa y el de la conexión y comprueba que sigan existiendo (ReferenceLock.SaveHoldingAsync): si un borrado ganó la carrera, aquí
    // no se guarda nada. Las referencias se arman a mano porque la empresa es la LLAVE de la fila: ReferenceLock.Collect sólo ve una
    // referencia nueva o modificada, y una fila que ya existía y recibe otra conexión no la modificaría. Una fila que se queda sin
    // proveedor no apunta a nadie y no toma ningún candado.
    private Task<int> SaveHoldingReferencesAsync(CancellationToken cancellationToken)
    {
        var assigned = dbContext.ChangeTracker.Entries<CompanyInvoicingProvider>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified && entry.Entity.ConnectionId is not null)
            .Select(entry => entry.Entity)
            .ToList();
        // Sólo guardar una asignación exige la transacción: las facturas y las tandas se guardan sueltas (la lista expira filas al leer).
        if (assigned.Count > 0 && dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(TransactionRequired);
        }

        return ReferenceLock.SaveHoldingAsync(
            dbContext,
            [
                new ReferenceGroup(
                    CompanyReferenceLock.Protocol,
                    References(assigned.Select(row => (row.TenantId, row.CompanyId)), InvoicingErrorCodes.AssignmentCompanyInvalid),
                    reference => Missing(reference, "CompanyId", "Esta empresa ya no existe.")),
                new ReferenceGroup(
                    IntegrationConnectionReferenceLock.Protocol,
                    References(
                        assigned.Select(row => (row.TenantId, row.ConnectionId!.Value)), InvoicingErrorCodes.AssignmentConnectionInvalid),
                    reference => Missing(reference, "ConnectionId", "Esta conexión ya no existe.")),
            ],
            cancellationToken);
    }

    // Distintas y siempre en el mismo orden, para que dos guardados con las mismas filas no se abracen.
    private static List<ReferenceToHold> References(IEnumerable<(Guid TenantId, Guid Id)> references, string notFoundCode) =>
    [
        .. references
            .Distinct()
            .OrderBy(reference => reference.TenantId)
            .ThenBy(reference => reference.Id)
            .Select(reference => new ReferenceToHold(reference.TenantId, reference.Id, notFoundCode)),
    ];

    private static InvoicingDomainException Missing(ReferenceToHold reference, string field, string message) =>
        new(reference.NotFoundCode, message, new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    /// <summary>La traducción sola, para probarla sin base. <c>null</c>: no es nuestra y sube tal cual.</summary>
    internal static Exception? Translate(Exception exception) => exception switch
    {
        // Primero: DbUpdateConcurrencyException hereda de DbUpdateException.
        DbUpdateConcurrencyException => new RequestConcurrencyException(
            "concurrency.conflict", "The resource changed while the update was being committed.", exception),
        // Ya hay una factura vigente de ese tipo para el pedido: el candado da la respuesta amable y el índice cierra la carrera.
        DbUpdateException update when IsUniqueViolation(update, InvoicingDbContext.InvoicesTenantOrderKindIndex) => new ResourceConflictException(
            InvoicingErrorCodes.InvoiceAlreadyExists, "The order already has a current invoice of that kind.", exception),
        // Lo mismo para la factura vigente de un Cobro de proyecto.
        DbUpdateException update when IsUniqueViolation(update, InvoicingDbContext.InvoicesTenantProjectChargeIndex) =>
            new ResourceConflictException(
                InvoicingErrorCodes.InvoiceAlreadyExists, "The project charge already has a current invoice.", exception),
        // Otra tanda tomó el pedido entre la consulta del handler y este guardado.
        DbUpdateException update when IsUniqueViolation(update, InvoicingDbContext.InvoiceBatchItemsTenantOrderOpenIndex) =>
            new ResourceConflictException(
                InvoicingErrorCodes.InvoiceBatchOrderInProgress, "An order is already in an unfinished invoice batch.", exception),
        // Otra empresa del tenant se quedó con la conexión entre la consulta del handler y este guardado.
        DbUpdateException update when IsUniqueViolation(update, InvoicingDbContext.TenantConnectionIndex) => new ResourceConflictException(
            InvoicingErrorCodes.AssignmentConnectionTaken, "Esa conexión ya factura para otra empresa.", exception),
        // Dos peticiones crearon la asignación de la misma empresa a la vez: la perdedora tenía una versión vieja.
        DbUpdateException update when IsUniqueViolation(update, InvoicingDbContext.PrimaryKeyName) => new RequestConcurrencyException(
            "concurrency.conflict", "The resource changed while the update was being committed.", exception),
        _ => null,
    };

    private static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException postgres
        && postgres.SqlState == PostgresErrorCodes.UniqueViolation
        && string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);

    private sealed class InvoicingTransaction(IDbContextTransaction transaction) : IInvoicingTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        // Disponer sin commit hace rollback, y el rollback es lo que suelta los candados.
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
