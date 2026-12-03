using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Application;

/// <summary>La base de una ausencia: el IBC del mes anterior al inicio de la cadena y los días que cotizó.</summary>
internal sealed record AbsenceBase(decimal Ibc, int Days, VacationIbcSource Source);

/// <summary>
/// De las ausencias registradas de un empleado, lo que el motor lee en una quincena (spec 2026-12-03, «Cálculo»). El monto no se
/// congela: cada quincena lo calcula de nuevo con lo que hay guardado, y la huella avisa si la base cambió.
/// </summary>
public sealed class AbsenceInputBuilder(IPayrollPeriodRepository periods, IPayrollResultStore results)
{
    private const int FullMonthDays = 30;

    /// <param name="absences">Todas las del empleado en la empresa: el ordinal y la base salen de la cadena entera.</param>
    public async Task<IReadOnlyList<AbsenceInput>> BuildAsync(
        PayrollPeriod period,
        Guid employeeId,
        HrContractSource contract,
        IReadOnlyList<Absence> absences,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(absences);

        var monthStart = new DateOnly(period.StartDate.Year, period.StartDate.Month, 1);
        var offsets = AbsenceChain.Offsets(absences);
        var heads = AbsenceChain.Heads(absences);
        var byId = absences.ToDictionary(absence => absence.Id);

        var inputs = new List<AbsenceInput>();
        foreach (var absence in absences
            .Where(item => AbsenceReach.IsInputOf(item, period.StartDate, period.EndDate))
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.Id.Value))
        {
            // The days outside the contract are never carried: the employee is blocked for them, or they belong to another contract.
            var from = Max(Max(absence.StartDate, monthStart), contract.StartDate);
            var to = Min(absence.EndDate, period.EndDate);
            to = contract.EndedOn is { } ended ? Min(to, ended) : to;
            if (to < from)
            {
                continue;
            }

            var head = byId[heads[absence.Id]];
            var previous = await BaseAsync(
                period.TenantId, period.CompanyId, employeeId, contract, head.StartDate, head.PreviousMonthIbc, cancellationToken);
            inputs.Add(new AbsenceInput(
                absence.Id.Value,
                absence.Type,
                from,
                to,
                offsets[absence.Id] + (from.DayNumber - absence.StartDate.DayNumber) + 1,
                previous.Ibc,
                previous.Days,
                previous.Source));
        }

        return inputs;
    }

    /// <summary>
    /// The base of the chain that starts on <paramref name="chainStart"/>: the IBC of the month before from QEP with the days it
    /// contributed (a partial month is not divided by 30); else the value typed on the first link; else the salary of the day before.
    /// </summary>
    internal async Task<AbsenceBase> BaseAsync(
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        HrContractSource contract,
        DateOnly chainStart,
        decimal? typedIbc,
        CancellationToken cancellationToken)
    {
        var settled = await PreviousMonthIbc.FindAsync(periods, results, tenantId, companyId, employeeId, chainStart, cancellationToken);
        if (settled is { Ibc: > 0m, Days: > 0 })
        {
            return new AbsenceBase(settled.Ibc, settled.Days, VacationIbcSource.Qep);
        }

        return typedIbc is { } typed
            ? new AbsenceBase(typed, FullMonthDays, VacationIbcSource.Typed)
            : new AbsenceBase(
                PreviousMonthIbc.SalaryOn(contract, chainStart.AddDays(-1)).Amount, FullMonthDays, VacationIbcSource.Salary);
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
