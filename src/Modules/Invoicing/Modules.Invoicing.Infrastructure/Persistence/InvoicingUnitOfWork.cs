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
            await SaveHoldingCompanyReferencesAsync(cancellationToken);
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

    public Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("HoldCompanyAssignmentAsync requires an open transaction (BeginTransactionAsync).");
        }

        return dbContext.Database.ExecuteSqlAsync(InvoicingAssignmentLock.Shared(tenantId, companyId), cancellationToken);
    }

    // company_providers.company_id es una referencia sin llave foránea. Asignar un proveedor toma el candado compartido de la empresa y
    // comprueba que siga existiendo (ReferenceLock.SaveHoldingAsync): si el borrado ganó la carrera, aquí no se guarda nada. Se arman a
    // mano porque la empresa es la LLAVE de la fila: ReferenceLock.Collect sólo ve una referencia nueva o modificada, y una fila que ya
    // existía y recibe otra conexión no la modificaría. Una fila que se queda sin proveedor no apunta a nadie y no toma el candado.
    private Task<int> SaveHoldingCompanyReferencesAsync(CancellationToken cancellationToken)
    {
        var references = dbContext.ChangeTracker.Entries<CompanyInvoicingProvider>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified && entry.Entity.ConnectionId is not null)
            .Select(entry => (entry.Entity.TenantId, Id: entry.Entity.CompanyId))
            .Distinct()
            .OrderBy(reference => reference.TenantId)
            .ThenBy(reference => reference.Id)
            .Select(reference => new ReferenceToHold(reference.TenantId, reference.Id, InvoicingErrorCodes.AssignmentCompanyInvalid))
            .ToList();
        // Sólo guardar una asignación exige la transacción: las facturas y las tandas se guardan sueltas (la lista expira filas al leer).
        if (references.Count > 0 && dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(TransactionRequired);
        }

        return CompanyReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            references,
            reference => new InvoicingDomainException(
                reference.NotFoundCode,
                "Esta empresa ya no existe.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["CompanyId"] = ["Esta empresa ya no existe."] }),
            cancellationToken);
    }

    /// <summary>La traducción sola, para probarla sin base. <c>null</c>: no es nuestra y sube tal cual.</summary>
    internal static Exception? Translate(Exception exception) => exception switch
    {
        // Primero: DbUpdateConcurrencyException hereda de DbUpdateException.
        DbUpdateConcurrencyException => new RequestConcurrencyException(
            "concurrency.conflict", "The resource changed while the update was being committed.", exception),
        // Ya hay una factura vigente de ese tipo para el pedido: el candado da la respuesta amable y el índice cierra la carrera.
        DbUpdateException update when IsUniqueViolation(update, InvoicingDbContext.InvoicesTenantOrderKindIndex) => new ResourceConflictException(
            InvoicingErrorCodes.InvoiceAlreadyExists, "The order already has a current invoice of that kind.", exception),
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
