using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Una ausencia por registrar, ya con su forma resuelta.</summary>
public sealed record AbsenceDraft(
    Guid TenantId,
    Guid CompanyId,
    Guid EmployeeId,
    AbsenceId Id,
    AbsenceType Type,
    DateOnly Start,
    DateOnly End,
    AbsenceId? ExtensionOf,
    decimal? PreviousMonthIbc,
    string? Notes,
    GeneralIllnessTopUpChoice TopUpChoice = GeneralIllnessTopUpChoice.CompanyPolicy,
    string? TopUpReason = null);

/// <summary>
/// Registrar y quitar ausencias, compartido por el registro directo y por la revisión de solicitudes: mismas reglas, misma
/// cadena de prórrogas, mismo bloqueo por huella y misma marca de «desactualizada». No guarda: quien llama lo hace en su unidad
/// de trabajo.
/// </summary>
public sealed class AbsenceRegistrar(
    AbsenceRules rules,
    IAbsenceRepository absences,
    IVacationRepository vacations,
    AbsenceLocks locks,
    PeriodActors actors,
    PayrollCompanies companies)
{
    public async Task<Absence> RegisterAsync(AbsenceDraft draft, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await rules.CheckAsync(
            draft.TenantId, draft.CompanyId, draft.EmployeeId, draft.Start, draft.End, cancellationToken);

        var today = await absences.ListByEmployeeAsync(draft.TenantId, draft.CompanyId, draft.EmployeeId, cancellationToken);
        AbsenceWrites.EnsureNoOverlap(
            today, await vacations.ListByEmployeeAsync(draft.TenantId, draft.CompanyId, draft.EmployeeId, cancellationToken),
            null, draft.Start, draft.End);

        var created = Absence.Create(
            draft.Id, draft.TenantId, draft.CompanyId, draft.EmployeeId, draft.Type, draft.Start, draft.End, draft.ExtensionOf,
            draft.PreviousMonthIbc, draft.Notes, now, draft.TopUpChoice, draft.TopUpReason);
        AbsenceRules.EnsureChain(today, created);

        IReadOnlyList<Absence> after = [.. today, created];
        await locks.EnsureUnlockedAsync(draft.TenantId, draft.CompanyId, today, after, cancellationToken);
        absences.Add(created);
        await locks.MarkReachedOutdatedAsync(
            draft.TenantId, draft.CompanyId, today, after,
            await actors.CurrentAsync(draft.TenantId, cancellationToken), now, cancellationToken);
        return created;
    }

    /// <summary>Lo que dejan de leer las quincenas también cuenta. Una ausencia que otra prorroga no se quita.</summary>
    public async Task RemoveAsync(Absence absence, DateTimeOffset now, CancellationToken cancellationToken)
    {
        PayrollCompanies.EnsureActive(
            await companies.RequireAsync(absence.TenantId, absence.CompanyId, cancellationToken),
            "An inactive company cannot change its absences.");

        var today = await absences.ListByEmployeeAsync(
            absence.TenantId, absence.CompanyId, absence.EmployeeId, cancellationToken);
        AbsenceRules.EnsureNoExtension(today, absence.Id);
        var after = today.Where(item => item.Id != absence.Id).ToList();
        await locks.EnsureUnlockedAsync(absence.TenantId, absence.CompanyId, today, after, cancellationToken);

        absences.Remove(absence);
        await locks.MarkReachedOutdatedAsync(
            absence.TenantId, absence.CompanyId, today, after,
            await actors.CurrentAsync(absence.TenantId, cancellationToken), now, cancellationToken);
    }
}
