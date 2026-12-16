using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Siigo.Application;
using Modules.Siigo.Domain;
using Npgsql;

namespace Modules.Siigo.Infrastructure.Persistence;

/// <summary>
/// Guarda y traduce las violaciones de la base a los códigos del contrato. Se discrimina por el <b>nombre</b> del índice y no sólo por
/// el SqlState: 23505 dice que se violó algún índice único, no cuál. Traducido acá y no en Application, que no referencia Npgsql
/// (<c>SiigoLayerTests</c>). Los índices únicos llegan con las tablas (migración <c>InitialSiigo</c>).
/// </summary>
internal sealed class SiigoUnitOfWork(SiigoDbContext dbContext) : ISiigoUnitOfWork
{
    // Spec 2026-12-12: la compañía de la configuración (siigo.settings.company_id) es una referencia sin llave foránea. Asignarla, o
    // cambiarla, toma el candado compartido de esa compañía y comprueba que siga existiendo (ReferenceLock.SaveHoldingAsync): si
    // el borrado ganó la carrera, aquí no se guarda nada y responde el código que ya devuelve la validación previa. El nombre de la
    // propiedad es el de la entidad (CompanyId: Guid?, nulo es «sin compañía»).
    private static readonly ReferenceSource SettingsCompany =
        new(typeof(SiigoSettings), nameof(SiigoSettings.CompanyId), SiigoErrorCodes.SettingsCompanyInvalid);

    private Task<int> SaveHoldingCompanyReferencesAsync(CancellationToken cancellationToken) =>
        CompanyReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            ReferenceLock.Collect(dbContext.ChangeTracker, SettingsCompany),
            reference => new SiigoDomainException(
                reference.NotFoundCode, $"Company '{reference.Id}' was not found in this tenant."),
            cancellationToken);

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await SaveHoldingCompanyReferencesAsync(cancellationToken);
        }
        catch (Exception exception) when (Translate(exception) is { } translated)
        {
            throw translated;
        }
    }

    public async Task<ISiigoTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new SiigoTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    /// <summary>La traducción sola, para probarla sin base. <c>null</c>: no es nuestra y sube tal cual.</summary>
    internal static Exception? Translate(Exception exception) => exception switch
    {
        // Primero: DbUpdateConcurrencyException hereda de DbUpdateException.
        DbUpdateConcurrencyException => new RequestConcurrencyException(
            "concurrency.conflict", "The resource changed while the update was being committed.", exception),
        // §5.3: otra conexión del tenant ya factura con esa empresa. Es un 409 al asesor, no una carrera que se reintente.
        DbUpdateException update when IsUniqueViolation(update, SiigoDbContext.SettingsTenantCompanyIndex) => new ResourceConflictException(
            SiigoErrorCodes.SettingsCompanyTaken, "Another Siigo connection of this tenant already invoices with that company.", exception),
        _ => null,
    };

    private static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException postgres
        && postgres.SqlState == PostgresErrorCodes.UniqueViolation
        && string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);

    private sealed class SiigoTransaction(IDbContextTransaction transaction) : ISiigoTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        // Disponer sin commit hace rollback, y el rollback es lo que suelta los candados.
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
