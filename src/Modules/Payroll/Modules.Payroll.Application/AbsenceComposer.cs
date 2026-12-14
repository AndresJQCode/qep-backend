using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// Arma el <see cref="AbsenceDto"/> de lo guardado: los días de nómina por quincena (<see cref="AbsenceCalendar"/>, el mismo que usa el
/// preview), quién paga y lo que se puede hacer. Todo se deriva al leer, con una sola lectura de las quincenas de la empresa.
/// </summary>
public sealed class AbsenceComposer(
    IAbsenceRepository absences,
    IVacationRepository vacations,
    IPayrollPeriodRepository periods,
    IPayrollHrDirectory hr,
    ICompanyPayrollSettingsRepository settings)
{
    private static readonly PayrollPeriodStatus[] FrozenStatuses = [PayrollPeriodStatus.Approved, PayrollPeriodStatus.Closed];

    /// <summary>Las del empleado en la empresa, del inicio más reciente al más viejo (desempate por id).</summary>
    public async Task<IReadOnlyList<AbsenceDto>> ListAsync(
        Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken)
    {
        var all = await absences.ListByEmployeeAsync(tenantId, companyId, employeeId, cancellationToken);
        return await ToDtosAsync(tenantId, companyId, employeeId, all, cancellationToken);
    }

    /// <summary>Las del empleado que tocan la quincena: tienen días entre su primer y su último día.</summary>
    public async Task<IReadOnlyList<AbsenceDto>> TouchingAsync(
        PayrollPeriod period, Guid employeeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        var all = await absences.ListByEmployeeAsync(period.TenantId, period.CompanyId, employeeId, cancellationToken);
        if (!all.Any(absence => absence.StartDate <= period.EndDate && absence.EndDate >= period.StartDate))
        {
            return [];
        }

        var touching = (await ToDtosAsync(period.TenantId, period.CompanyId, employeeId, all, cancellationToken))
            .Where(dto => dto.StartDate <= period.EndDate && dto.EndDate >= period.StartDate)
            .ToList();
        return touching;
    }

    /// <summary>
    /// Las ausencias que tocan la quincena, de los empleados con nombre en <paramref name="names"/> (filas y excluidos), sin notas. Los
    /// días son los de nómina en ESTA quincena. Sólo para mostrar: Hr se lee otra vez para el contrato, también en una quincena
    /// Aprobada o Cerrada, cuyo resultado no cambia por eso.
    /// </summary>
    public async Task<IReadOnlyList<PeriodAbsenceDto>> PeriodAsync(
        PayrollPeriod period, IReadOnlyDictionary<Guid, string> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(names);
        var touching = (await absences.ListOverlappingAsync(
                period.TenantId, period.CompanyId, period.StartDate, period.EndDate, cancellationToken))
            .Where(absence => names.ContainsKey(absence.EmployeeId))
            .ToList();
        if (touching.Count == 0)
        {
            return [];
        }

        var contracts = (await hr.ListEmployeesAsync(
                period.TenantId, period.CompanyId, period.StartDate, period.EndDate, cancellationToken))
            .ToDictionary(employee => employee.EmployeeId, employee => (IReadOnlyList<AbsenceContract>)employee.Contracts
                .Select(contract => new AbsenceContract(contract.StartDate, contract.EndedOn))
                .ToList());
        var vacationsByEmployee = (await vacations.ListOverlappingAsync(
                period.TenantId, period.CompanyId, period.StartDate, period.EndDate, cancellationToken))
            .ToLookup(vacation => vacation.EmployeeId);

        var result = new List<PeriodAbsenceDto>();
        foreach (var group in touching.GroupBy(absence => absence.EmployeeId))
        {
            // The day number does not change the days of a quincena, only who pays them: 1 is enough here.
            var spans = group.Select(absence => new AbsenceSpan(absence.Id, absence.Type, absence.StartDate, absence.EndDate, 1)).ToList();
            var ranges = vacationsByEmployee[group.Key]
                .Where(vacation => vacation.Kind == VacationKind.Enjoyed)
                .Select(vacation => new AbsenceVacationRange(vacation.StartDate, vacation.EndDate))
                .ToList();
            var quincena = AbsenceCalendar
                .Quincenas(spans, ranges, contracts.GetValueOrDefault(group.Key) ?? [])
                .FirstOrDefault(item => item.Start == period.StartDate);
            foreach (var absence in group)
            {
                result.Add(new PeriodAbsenceDto(
                    absence.EmployeeId,
                    names[absence.EmployeeId],
                    absence.Type.ToString(),
                    absence.StartDate,
                    absence.EndDate,
                    quincena?.Shares.FirstOrDefault(share => share.Id == absence.Id)?.Days ?? 0));
            }
        }

        return result
            .OrderBy(item => item.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.StartDate)
            .ThenBy(item => item.EmployeeId)
            .ToList();
    }

    private async Task<IReadOnlyList<AbsenceDto>> ToDtosAsync(
        Guid tenantId, Guid companyId, Guid employeeId, IReadOnlyList<Absence> all, CancellationToken cancellationToken)
    {
        if (all.Count == 0)
        {
            return [];
        }

        var byStart = (await periods.ListAsync(tenantId, companyId, cancellationToken)).ToDictionary(period => period.StartDate);
        var companySetting = ((await settings.FindAsync(tenantId, companyId, cancellationToken))?.GeneralIllnessTopUp
            ?? CompanyPayrollSettings.DefaultGeneralIllnessTopUp).ToString();
        var employeeVacations = await vacations.ListByEmployeeAsync(tenantId, companyId, employeeId, cancellationToken);
        var contracts = (await hr.ListEmployeesAsync(
                tenantId, companyId, all.Min(absence => absence.StartDate), all.Max(absence => absence.EndDate), cancellationToken))
            .FirstOrDefault(employee => employee.EmployeeId == employeeId)?.Contracts
            .Select(contract => new AbsenceContract(contract.StartDate, contract.EndedOn))
            .ToList() ?? [];

        var offsets = AbsenceChain.Offsets(all);
        var quincenas = AbsenceDays.QuincenasOf(all, offsets, employeeVacations, contracts);
        return all
            .Select(absence =>
            {
                var (days, paidBy) = AbsenceDays.Of(absence.Id, absence.StartDate, absence.EndDate, quincenas);
                var reach = AbsenceChain.WithDescendants(all, [absence.Id]);
                var frozen = AbsenceLocks.ReachedStarts(all.Where(item => reach.Contains(item.Id)))
                    .Any(start => byStart.GetValueOrDefault(start) is { } period && FrozenStatuses.Contains(period.Status));
                return new AbsenceDto(
                    absence.Id.Value,
                    absence.EmployeeId,
                    absence.Type.ToString(),
                    absence.StartDate,
                    absence.EndDate,
                    absence.ExtensionOf?.Value,
                    absence.PreviousMonthIbc,
                    absence.Notes,
                    days,
                    paidBy,
                    absence.Version,
                    // An absence that another one extends cannot be deleted (the chain would break): the screen does not offer it.
                    new AbsenceCanDto(Update: !frozen, Delete: !frozen && !all.Any(item => item.ExtensionOf == absence.Id)),
                    Absence.TopUpApplies(absence.Type, absence.ExtensionOf)
                        ? new AbsenceTopUpDto(absence.TopUpChoice.ToString(), absence.TopUpReason, companySetting)
                        : null);
            })
            .ToList();
    }
}

/// <summary>El paso del calendario puro al contrato HTTP: lo comparten el DTO guardado y el preview.</summary>
internal static class AbsenceDays
{
    public static IReadOnlyList<AbsenceQuincena> QuincenasOf(
        IReadOnlyList<Absence> absences,
        IReadOnlyDictionary<AbsenceId, int> offsets,
        IReadOnlyList<Vacation> vacations,
        IReadOnlyList<AbsenceContract> contracts) =>
        AbsenceCalendar.Quincenas(
            absences.Select(absence => new AbsenceSpan(absence.Id, absence.Type, absence.StartDate, absence.EndDate, offsets[absence.Id] + 1)).ToList(),
            // A compensated vacation takes no days: it never pushes an absence day out.
            vacations
                .Where(vacation => vacation.Kind == VacationKind.Enjoyed)
                .Select(vacation => new AbsenceVacationRange(vacation.StartDate, vacation.EndDate))
                .ToList(),
            contracts);

    /// <summary>The payroll days of one absence in each quincena it touches, and who pays them over the whole absence.</summary>
    public static (IReadOnlyList<AbsenceQuincenaDto> Quincenas, IReadOnlyList<AbsencePaidByDto> PaidBy) Of(
        AbsenceId id, DateOnly start, DateOnly end, IReadOnlyList<AbsenceQuincena> quincenas)
    {
        var mine = quincenas.Where(quincena => quincena.Start <= end && quincena.End >= start).ToList();
        var days = mine
            .Select(quincena => new AbsenceQuincenaDto(
                quincena.Start, quincena.End, quincena.Shares.FirstOrDefault(share => share.Id == id)?.Days ?? 0))
            .ToList();
        var paidBy = mine
            .SelectMany(quincena => quincena.Shares.Where(share => share.Id == id).SelectMany(share => share.Payers))
            .GroupBy(item => item.Payer)
            .OrderBy(group => group.Key)
            .Select(group => new AbsencePaidByDto(group.Key.ToString(), group.Sum(item => item.Days)))
            .ToList();
        return (days, paidBy);
    }
}
