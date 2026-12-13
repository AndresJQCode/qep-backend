using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Wholesale.Application;
using Modules.Wholesale.Domain;
using Npgsql;

namespace Modules.Wholesale.Infrastructure.Persistence;

/// <summary>
/// Guarda y traduce las violaciones de la base a los códigos del contrato. Se discrimina por el <b>nombre</b> del índice o de la
/// FK y no sólo por el SqlState: 23505 dice que se violó algún índice único, no cuál. Traducido acá y no en Application, que no
/// referencia Npgsql (<c>WholesaleLayerTests</c>).
/// </summary>
internal sealed class WholesaleUnitOfWork(WholesaleDbContext dbContext) : IWholesaleUnitOfWork
{
    public void DiscardPendingChanges() => dbContext.ChangeTracker.Clear();

    // Copia de PurchasesUnitOfWork.BeginTransactionAsync: el Dispose sin Commit deshace todo.
    public async Task<IWholesaleTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new WholesaleTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    // El candado se suelta con la transacción: sin una abierta no serializaría nada.
    public async Task LockCustomerReferencesAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Locking customer references requires an open Wholesale transaction.");
        }

        await dbContext.Database.ExecuteSqlAsync(CustomerReferenceLock.Exclusive(tenantId, customerId), cancellationToken);
    }

    // Spec 2026-12-12: la compañía facturadora de un distribuidor (wholesale.distributors.billing_company_id) es una referencia sin
    // llave foránea. Guardar un distribuidor nuevo, o con otra compañía, toma el candado compartido de esa compañía y comprueba que
    // siga existiendo (ReferenceLock.SaveHoldingAsync): si el borrado ganó la carrera, aquí no se guarda nada y responde el código
    // que ya devuelve la validación previa (WholesaleConflicts.CompanyInvalid).
    private static readonly ReferenceSource DistributorCompany =
        new(typeof(Distributor), nameof(Distributor.BillingCompanyId), WholesaleErrorCodes.DistributorCompanyInvalid);

    private static WholesaleDomainException CompanyNotFound() =>
        new(WholesaleErrorCodes.DistributorCompanyInvalid,
            "La empresa no existe, está inactiva o su documento no sirve para el proveedor del distribuidor.");

    // El mismo protocolo que SaveHoldingAsync (candado y después existencia, en READ COMMITTED), adelantado: invitar y editar
    // escriben el correo de la compañía (companies.companies) antes de guardar, en esta misma transacción. Si el compartido se
    // tomara recién al guardar, ese UPDATE ya tendría el candado de fila que el DELETE de la compañía necesita mientras el borrado
    // tiene el exclusivo, y la base abortaría uno con 40P01. Pedirlo otra vez al guardar no espera. Calco de SupportUnitOfWork.
    public async Task HoldCompanyReferenceAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        if (!await CompanyReferenceLock.Protocol.HoldAsync(dbContext.Database, tenantId, companyId, cancellationToken))
        {
            throw CompanyNotFound();
        }
    }

    private Task<int> SaveHoldingCompanyReferencesAsync(CancellationToken cancellationToken) =>
        CompanyReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            ReferenceLock.Collect(dbContext.ChangeTracker, DistributorCompany),
            _ => CompanyNotFound(),
            cancellationToken);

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

    /// <summary>La traducción sola, para probarla sin base. <c>null</c>: no es nuestra y sube tal cual.</summary>
    internal static Exception? Translate(Exception exception) => exception switch
    {
        // Antes que DbUpdateException, de la que hereda: al revés saldría como 500 en vez de 412.
        DbUpdateConcurrencyException => new RequestConcurrencyException(
            "concurrency.conflict", "The resource changed while the update was being committed.", exception),
        DbUpdateException update when IsViolation(
            update, PostgresErrorCodes.UniqueViolation, WholesaleDbContext.DistributorIdentificationIndex) =>
            new ResourceConflictException(
                WholesaleErrorCodes.DistributorIdentificationTaken,
                "Another distributor already has that identification number.",
                exception),
        // Dos aceptaciones vinculando el mismo tenant a la vez: el servicio de invitación relee una vez.
        DbUpdateException update when IsViolation(update, PostgresErrorCodes.UniqueViolation, WholesaleDbContext.DistributorTenantIndex) =>
            new ResourceConflictException(
                WholesaleErrorCodes.DistributorAlreadyLinked,
                "That organization is already a distributor of this wholesaler.",
                exception),
        _ => null,
    };

    private static bool IsViolation(DbUpdateException exception, string sqlState, string constraintName) =>
        exception.InnerException is PostgresException postgres
        && postgres.SqlState == sqlState
        && string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);

    private sealed class WholesaleTransaction(IDbContextTransaction transaction) : IWholesaleTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
