using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Unas vacaciones por registrar, ya con su forma resuelta.</summary>
/// <param name="TypedBusinessDays">Los días tecleados de una <c>External</c>; con <c>Qep</c> se calculan y no se usan.</param>
public sealed record VacationDraft(
    Guid TenantId,
    Guid CompanyId,
    Guid EmployeeId,
    VacationId Id,
    VacationKind Kind,
    VacationOrigin Origin,
    DateOnly Start,
    DateOnly End,
    int? TypedBusinessDays,
    decimal? PreviousMonthIbc,
    IReadOnlyList<ExternalVacationMonth> ExternalMonths,
    decimal? CompensatedDays);

/// <summary>
/// Registrar y quitar vacaciones, compartido por el registro directo y por la revisión de solicitudes: mismas reglas, mismo
/// bloqueo por huella y misma marca de «desactualizada». No guarda: quien llama lo hace en su unidad de trabajo.
/// </summary>
public sealed class VacationRegistrar(
    VacationRules rules,
    IVacationRepository vacations,
    IAbsenceRepository absences,
    VacationLocks locks,
    PeriodActors actors,
    PayrollCompanies companies)
{
    public async Task<Vacation> RegisterAsync(VacationDraft draft, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var facts = await rules.CheckAsync(
            draft.TenantId, draft.CompanyId, draft.EmployeeId, draft.Origin, draft.Start, draft.End, cancellationToken, draft.Kind);

        var today = await vacations.ListByEmployeeAsync(draft.TenantId, draft.CompanyId, draft.EmployeeId, cancellationToken);
        VacationWrites.EnsureNoOverlap(
            today, await absences.ListByEmployeeAsync(draft.TenantId, draft.CompanyId, draft.EmployeeId, cancellationToken), null,
            draft.Start, draft.End, draft.Kind);

        var created = Vacation.Create(
            draft.Id, draft.TenantId, draft.CompanyId, draft.EmployeeId, draft.Origin, draft.Start, draft.End,
            VacationWrites.BusinessDaysOf(draft.Kind, draft.Origin, draft.TypedBusinessDays, facts),
            VacationWrites.ReturnDateOf(draft.Kind, draft.Start, facts),
            draft.PreviousMonthIbc, draft.ExternalMonths, now, draft.Kind, draft.CompensatedDays);

        await locks.EnsureUnlockedAsync(draft.TenantId, draft.CompanyId, draft.EmployeeId, today, [.. today, created], cancellationToken);
        vacations.Add(created);
        await locks.MarkReachedOutdatedAsync(
            draft.TenantId, draft.CompanyId, [created], await actors.CurrentAsync(draft.TenantId, cancellationToken), now, cancellationToken);
        return created;
    }

    /// <summary>Lo que dejan de leer las quincenas también cuenta: el mismo bloqueo por huella que editarlas.</summary>
    public async Task RemoveAsync(Vacation vacation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        PayrollCompanies.EnsureActive(
            await companies.RequireAsync(vacation.TenantId, vacation.CompanyId, cancellationToken),
            "An inactive company cannot change its vacations.");

        var today = await vacations.ListByEmployeeAsync(
            vacation.TenantId, vacation.CompanyId, vacation.EmployeeId, cancellationToken);
        await locks.EnsureUnlockedAsync(
            vacation.TenantId, vacation.CompanyId, vacation.EmployeeId, today,
            today.Where(item => item.Id != vacation.Id).ToList(), cancellationToken);

        vacations.Remove(vacation);
        await locks.MarkReachedOutdatedAsync(
            vacation.TenantId, vacation.CompanyId, [vacation], await actors.CurrentAsync(vacation.TenantId, cancellationToken), now,
            cancellationToken);
    }
}
