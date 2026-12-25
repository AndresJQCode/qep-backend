using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Infrastructure.Persistence;

internal sealed class PayrollUnitOfWork(PayrollDbContext dbContext) : IPayrollUnitOfWork
{
    private const string ConceptNameIndex = "IX_concepts_tenant_company_kind_normalized_name";
    private const string CompanySettingsIndex = "IX_company_settings_tenant_company";
    private const string PeriodNoteKey = "PK_period_notes";
    private const string VacationBalanceIndex = "IX_vacation_balances_tenant_company_employee";
    private const string PeriodStartIndex = "IX_periods_tenant_company_start";
    private const string VacationOverlapConstraint = "EX_vacations_no_overlap";
    private const string AbsenceOverlapConstraint = "EX_absences_no_overlap";
    private const string AbsenceExtensionIndex = "UX_absences_extension_of";
    private const string AbsenceExtensionForeignKey = "FK_absences_absences_extension_of";
    private const string LeaveRequestOverlapConstraint = "EX_leave_requests_no_overlap";

    // Spec 2026-12-12: payroll.concepts.company_id y payroll.recurring_concepts.company_id nombran una compañía sin llave foránea
    // (las demás tablas de nómina sí la tienen y las frena PostgreSQL). Crear uno toma el candado compartido de esa compañía y
    // comprueba que siga existiendo (ReferenceLock.SaveHoldingAsync): si el borrado ganó la carrera, aquí no se guarda nada y
    // responde el 404 que ya devuelve la validación previa (PayrollCompanies.RequireAsync).
    private static readonly ReferenceSource[] CompanyReferenceSources =
    [
        new(typeof(PayrollConcept), nameof(PayrollConcept.CompanyId), PayrollErrorCodes.CompanyNotFound),
        new(typeof(RecurringConcept), nameof(RecurringConcept.CompanyId), PayrollErrorCodes.CompanyNotFound),
    ];

    private Task<int> SaveHoldingCompanyReferencesAsync(CancellationToken cancellationToken) =>
        CompanyReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            ReferenceLock.Collect(dbContext.ChangeTracker, CompanyReferenceSources),
            reference => new ResourceNotFoundException(
                PayrollErrorCodes.CompanyNotFound, $"Company '{reference.Id}' was not found."),
            cancellationToken);

    public async Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken) =>
        await dbContext.Database.BeginTransactionAsync(cancellationToken);

    // pg_advisory_xact_lock de dos claves (espacio aparte del de una clave, catálogo en AdvisoryLockNamespaces): el namespace y
    // hashtext("<tenantId>:<companyId>:<employeeId>"), que es estable porque hashtext es determinista y los tres ids se escriben en
    // su forma canónica (minúsculas, con guiones). Se libera con el commit o el rollback de la transacción abierta.
    public async Task LockCompensationRequestsAsync(
        Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockCompensationRequestsAsync exige la transacción de BeginTransactionAsync.");
        }

        var key = $"{tenantId}:{companyId}:{employeeId}";
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({AdvisoryLockNamespaces.PayrollCompensationRequest}, hashtext({key}))",
            cancellationToken);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        await PersistAsync(cancellationToken);

        // Con la transacción de BeginTransactionAsync abierta, guardar es confirmar (y soltar el candado).
        if (dbContext.Database.CurrentTransaction is { } transaction)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    public Task FlushAsync(CancellationToken cancellationToken) =>
        dbContext.Database.CurrentTransaction is null
            ? throw new InvalidOperationException("FlushAsync exige la transacción de BeginTransactionAsync.")
            : PersistAsync(cancellationToken);

    public void DiscardPendingChanges() => dbContext.ChangeTracker.Clear();

    private async Task PersistAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveHoldingCompanyReferencesAsync(cancellationToken);
        }
        // Traducido acá y no en Application, que no referencia EF Core. La versión del período (y la de la configuración) es el
        // token de concurrencia de toda escritura (412).
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The payroll record changed while the update was being committed.",
                exception);
        }
        // El nombre de un concepto es único por empresa y tipo, archivados incluidos: se discrimina por nombre de índice y no sólo
        // por 23505, porque cada índice es una deduplicación distinta.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, ConceptNameIndex))
        {
            throw new ResourceConflictException(
                PayrollErrorCodes.ConceptNameTaken, "Ya existe un concepto con ese nombre.", exception);
        }
        // Dos primeras escrituras de la configuración a la vez (R-17): la que llega segunda cargó «sin configuración» y ya no es cierto.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, CompanySettingsIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The company payroll settings were saved by someone else.",
                exception);
        }
        // Dos primeras cargas del saldo de vacaciones del mismo empleado a la vez: la segunda cargó «sin saldo» y ya no es cierto.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, VacationBalanceIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The vacation balance was saved by someone else.",
                exception);
        }
        // Dos primeras notas del mismo empleado a la vez: el INSERT de la segunda choca con la clave antes de que el UPDATE del período
        // levante el token de versión. Es el mismo 412: cargó «sin nota» y ya no es cierto.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, PeriodNoteKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The period note was saved by someone else.",
                exception);
        }
        // Dos ensure-current a la vez abren la misma quincena. Es un código interno: no sale por HTTP, lo atrapa EnsureCurrentPeriods.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, PeriodStartIndex))
        {
            throw new ResourceConflictException(
                PayrollErrorCodes.PeriodAlreadyExists, "That payroll period already exists.", exception);
        }
        // Dos registros que se solapan a la vez: la validación del handler no ve el insert concurrente y la restricción EXCLUDE sí.
        catch (DbUpdateException exception) when (UniqueViolation.IsExclusion(exception, VacationOverlapConstraint))
        {
            throw new ResourceConflictException(
                PayrollErrorCodes.VacationOverlap, "Se cruzan con otras vacaciones de este empleado.", exception);
        }
        // Two requests of the same days sent at once: the handler check misses the concurrent insert, the constraint does not.
        catch (DbUpdateException exception) when (UniqueViolation.IsExclusion(exception, LeaveRequestOverlapConstraint))
        {
            throw new ResourceConflictException(
                PayrollErrorCodes.VacationOverlap, "Ya tienes una solicitud pendiente que se cruza con esas fechas.", exception);
        }
        // Same for two absences that overlap at once.
        catch (DbUpdateException exception) when (UniqueViolation.IsExclusion(exception, AbsenceOverlapConstraint))
        {
            throw new ResourceConflictException(
                PayrollErrorCodes.AbsenceOverlap, "The employee already has an absence that overlaps those dates.", exception);
        }
        // Two absences that extend the same one at once, or one that is deleted while another extends it: the chain no longer holds.
        catch (DbUpdateException exception) when (
            UniqueViolation.Is(exception, AbsenceExtensionIndex)
            || UniqueViolation.IsRestrictedForeignKey(exception, AbsenceExtensionForeignKey))
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.AbsenceExtensionInvalid, "The chain of extensions of this absence changed while it was being saved.");
        }
    }
}
