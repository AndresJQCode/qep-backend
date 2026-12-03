using System.Globalization;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// Arma el <see cref="VacationDto"/> de lo guardado: los días de nómina por quincena, la quincena que paga con su estado de hoy y lo
/// que se puede hacer. Todo se deriva al leer (no hay columna de estado), con una sola lectura de las quincenas de la empresa.
/// </summary>
public sealed class VacationComposer(IVacationRepository vacations, IPayrollPeriodRepository periods, IPayrollHrDirectory hr)
{
    private static readonly PayrollPeriodStatus[] FrozenStatuses = [PayrollPeriodStatus.Approved, PayrollPeriodStatus.Closed];

    /// <summary>Las del empleado en la empresa, del inicio más reciente al más viejo (desempate por id).</summary>
    public async Task<IReadOnlyList<VacationDto>> ListAsync(
        Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken)
    {
        var all = await vacations.ListByEmployeeAsync(tenantId, companyId, employeeId, cancellationToken);
        if (all.Count == 0)
        {
            return [];
        }

        var byStart = await PeriodsByStartAsync(tenantId, companyId, cancellationToken);
        var employees = await ContractsAsync(tenantId, companyId, all, cancellationToken);
        return all.Select(vacation => ToDto(vacation, byStart, ContractOf(employees, vacation))).ToList();
    }

    /// <summary>
    /// Those that touch the period: pay in it or have days in it. <paramref name="snapshot"/> is the saved result of the employee in an
    /// Approved or Closed period: the days of THIS quincena come from it (<see cref="SnapshotDays"/>), not from Hr as it is today;
    /// the other quincenas of the vacation, and any one the snapshot cannot tell, are the live count, only to show.
    /// </summary>
    public async Task<IReadOnlyList<VacationDto>> TouchingAsync(
        PayrollPeriod period, Guid employeeId, EmployeeResult? snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        var touching = (await vacations.ListOverlappingAsync(
                period.TenantId, period.CompanyId, period.StartDate, period.EndDate, cancellationToken))
            .Where(vacation => vacation.EmployeeId == employeeId)
            .OrderByDescending(vacation => vacation.StartDate)
            .ThenBy(vacation => vacation.Id.Value)
            .ToList();
        if (touching.Count == 0)
        {
            return [];
        }

        var byStart = await PeriodsByStartAsync(period.TenantId, period.CompanyId, cancellationToken);
        var employees = await ContractsAsync(period.TenantId, period.CompanyId, touching, cancellationToken);
        return touching
            .Select(vacation =>
            {
                var dto = ToDto(vacation, byStart, ContractOf(employees, vacation));
                if (snapshot is null || SnapshotDays(snapshot, touching, vacation, period.StartDate) is not { } days)
                {
                    return dto;
                }

                return dto with
                {
                    Quincenas = dto.Quincenas
                        .Select(item => item.StartDate == period.StartDate ? item with { Days = days } : item)
                        .ToList(),
                };
            })
            .ToList();
    }

    /// <summary>
    /// The days of <paramref name="vacation"/> in the quincena that starts on <paramref name="quincenaStart"/>, as the saved result
    /// has them: with it the only vacation of the employee in the quincena, the result's <c>VacationDays</c>; with several, the photo
    /// the result froze for that vacation (it has one only in the quincena that paid it). Null when the result cannot tell.
    /// </summary>
    internal static int? SnapshotDays(
        EmployeeResult snapshot, IReadOnlyCollection<Vacation> ofTheEmployee, Vacation vacation, DateOnly quincenaStart)
    {
        // A compensated vacation has no days: it does not count as another vacation of the quincena.
        if (ofTheEmployee.Count(item => item.EmployeeId == vacation.EmployeeId && item.Kind == VacationKind.Enjoyed) == 1)
        {
            return snapshot.Liquidation.VacationDays;
        }

        return snapshot.Liquidation.VacationPhotos
            .FirstOrDefault(photo => photo.VacationId == vacation.Id.Value)?
            .Quincenas
            .FirstOrDefault(item => item.Start == quincenaStart)?.Days;
    }

    /// <summary>
    /// The employees as Hr has them over the range the vacations span, to find the contract of each: the one in force on its first
    /// day, which is what its days are counted over (<see cref="VacationCalendar.PayrollDays(DateOnly, DateOnly, AbsenceContract?)"/>).
    /// </summary>
    internal async Task<IReadOnlyList<HrEmployeeSource>> ContractsAsync(
        Guid tenantId, Guid companyId, IReadOnlyList<Vacation> list, CancellationToken cancellationToken) =>
        await hr.ListEmployeesAsync(tenantId, companyId, list.Min(vacation => vacation.StartDate), list.Max(vacation => vacation.EndDate), cancellationToken);

    /// <summary>The contract in force on the first day of the vacation; nobody's when Hr has none (the days are then the plain count).</summary>
    internal static AbsenceContract? ContractOf(IReadOnlyList<HrEmployeeSource> employees, Vacation vacation)
    {
        var contract = employees
            .FirstOrDefault(employee => employee.EmployeeId == vacation.EmployeeId)?
            .Contracts
            .FirstOrDefault(candidate =>
                candidate.StartDate <= vacation.StartDate && (candidate.EndedOn is null || candidate.EndedOn >= vacation.StartDate));
        return contract is null ? null : new AbsenceContract(contract.StartDate, contract.EndedOn);
    }

    private async Task<IReadOnlyDictionary<DateOnly, PayrollPeriod>> PeriodsByStartAsync(
        Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
        (await periods.ListAsync(tenantId, companyId, cancellationToken)).ToDictionary(period => period.StartDate);

    internal static VacationDto ToDto(
        Vacation vacation, IReadOnlyDictionary<DateOnly, PayrollPeriod> periodsByStart, AbsenceContract? contract)
    {
        var paying = VacationReach.PayingQuincena(vacation);
        VacationPaidInDto? paidIn = null;
        if (paying is { } quincena)
        {
            var existing = periodsByStart.GetValueOrDefault(quincena.Start);
            paidIn = new VacationPaidInDto(quincena.Start, quincena.End, existing?.Id.Value, existing?.Status.ToString());
        }

        // A frozen quincena (Approved or Closed) is a snapshot: the vacations it reads cannot change under it.
        var frozen = VacationReach.QuincenaStarts(vacation)
            .Any(start => periodsByStart.GetValueOrDefault(start) is { } period && FrozenStatuses.Contains(period.Status));

        return new VacationDto(
            vacation.Id.Value,
            vacation.EmployeeId,
            vacation.Origin.ToString(),
            vacation.StartDate,
            vacation.EndDate,
            vacation.BusinessDays,
            vacation.ReturnDate,
            vacation.PreviousMonthIbc,
            // A compensated vacation takes no days in any quincena: it is only paid.
            vacation.Kind == VacationKind.Compensated
                ? []
                : VacationCalendar.PayrollDays(vacation.StartDate, vacation.EndDate, contract)
                    .Select(days => new VacationQuincenaDto(days.Start, days.End, days.Days))
                    .ToList(),
            paidIn,
            vacation.ExternalMonths
                .OrderBy(month => month.Month)
                .Select(month => new ExternalVacationMonthDto(
                    month.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    month.VacationPay, month.HealthAdvance, month.PensionAdvance, month.SolidarityFundAdvance))
                .ToList(),
            vacation.Version,
            new VacationCanDto(Update: !frozen, Delete: !frozen),
            vacation.Kind.ToString(),
            vacation.CompensatedDays);
    }
}
