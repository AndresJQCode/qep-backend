using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Application;

/// <summary>La base de una ausencia: el IBC del mes anterior al inicio de la cadena y los días que cotizó.</summary>
internal sealed record AbsenceBase(decimal Ibc, int Days, VacationIbcSource Source)
{
    /// <summary>
    /// La base tecleada o del salario, sin pasar de 25 SMMLV (R-3): nadie cotiza por encima. La de QEP sale con el tope
    /// mensual sin prorratear: en un mes parcial, la base por día puede superar tope ÷ 30 (pendiente, ver el spec).
    /// </summary>
    public AbsenceBase CappedBy(LegalValueSet legal) =>
        Source == VacationIbcSource.Qep ? this : this with { Ibc = Math.Min(Ibc, legal.IbcCapSmmlv.Value * legal.Smmlv.Value) };
}

/// <summary>
/// De las ausencias registradas de un empleado, lo que el motor lee en una quincena (spec 2026-12-03, «Cálculo»). El monto no se
/// congela: cada quincena lo calcula de nuevo con lo que hay guardado, y la huella avisa si la base cambió.
/// </summary>
public sealed class AbsenceInputBuilder(IPayrollPeriodRepository periods, IPayrollResultStore results)
{
    private const int FullMonthDays = 30;

    /// <param name="absences">Todas las del empleado en la empresa: el ordinal y la base salen de la cadena entera.</param>
    /// <param name="legal">La foto del período: de ahí sale el tope de la base.</param>
    public async Task<IReadOnlyList<AbsenceInput>> BuildAsync(
        PayrollPeriod period,
        Guid employeeId,
        HrContractSource contract,
        IReadOnlyList<Absence> absences,
        LegalValueSet legal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(absences);
        ArgumentNullException.ThrowIfNull(legal);

        var monthStart = new DateOnly(period.StartDate.Year, period.StartDate.Month, 1);
        var offsets = AbsenceChain.Offsets(absences);
        var heads = AbsenceChain.Heads(absences);
        var byId = absences.ToDictionary(absence => absence.Id);

        // Several absences of the same month share the month before: read once.
        var settledMonths = new Dictionary<DateOnly, SettledMonthIbc?>();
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
            var chainMonth = new DateOnly(head.StartDate.Year, head.StartDate.Month, 1);
            if (!settledMonths.TryGetValue(chainMonth, out var settled))
            {
                settled = await PreviousMonthIbc.FindAsync(
                    periods, results, period.TenantId, period.CompanyId, employeeId, chainMonth, cancellationToken);
                settledMonths.Add(chainMonth, settled);
            }

            var previous = BaseOf(settled, contract, head).CappedBy(legal);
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
    /// The base of the chain that starts with <paramref name="head"/>, without its cap (<see cref="AbsenceBase.CappedBy"/>): the IBC of
    /// the month before from QEP with the days it contributed (a partial month is not divided by 30); else the value typed on the first
    /// link; else the salary of the day before.
    /// </summary>
    internal async Task<AbsenceBase> BaseAsync(Absence head, HrContractSource contract, CancellationToken cancellationToken) =>
        BaseOf(
            await PreviousMonthIbc.FindAsync(
                periods, results, head.TenantId, head.CompanyId, head.EmployeeId, head.StartDate, cancellationToken),
            contract,
            head);

    private static AbsenceBase BaseOf(SettledMonthIbc? settled, HrContractSource contract, Absence head)
    {
        if (settled is { Ibc: > 0m, Days: > 0 })
        {
            return new AbsenceBase(settled.Ibc, settled.Days, VacationIbcSource.Qep);
        }

        return head.PreviousMonthIbc is { } typed
            ? new AbsenceBase(typed, FullMonthDays, VacationIbcSource.Typed)
            : new AbsenceBase(
                PreviousMonthIbc.SalaryOn(contract, head.StartDate.AddDays(-1)).Amount, FullMonthDays, VacationIbcSource.Salary);
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
