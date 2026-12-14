using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Application;

/// <summary>La base de una ausencia: el IBC del mes anterior al inicio de la cadena y los días que cotizó.</summary>
internal sealed record AbsenceBase(decimal Ibc, int Days, VacationIbcSource Source)
{
    private const int FullMonthDays = 30;

    /// <summary>
    /// La base por día nunca pasa de 25 SMMLV ÷ 30, en las tres fuentes (R-3 y A-3): nadie cotiza por encima. La tecleada y la del
    /// salario van con 30 días, así que el tope es el mensual; la de QEP, con los días cotizados del mes parcial, porque su IBC salió
    /// con el tope mensual sin prorratear. El tope se redondea a centavos, como la base tecleada (18,2): un SMMLV cuyo tope no divide
    /// por 30 daría 28 dígitos en la traza.
    /// </summary>
    public AbsenceBase CappedBy(LegalValueSet legal) =>
        this with
        {
            Ibc = Math.Min(
                Ibc,
                Math.Round(legal.IbcCapSmmlv.Value * legal.Smmlv.Value * Days / FullMonthDays, 2, MidpointRounding.AwayFromZero)),
        };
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
    /// <param name="topUp">El ajuste de la empresa; sólo lo lleva la incapacidad común con su día 1 o 2 en esta quincena.</param>
    public async Task<IReadOnlyList<AbsenceInput>> BuildAsync(
        PayrollPeriod period,
        Guid employeeId,
        HrContractSource contract,
        IReadOnlyList<Absence> absences,
        LegalValueSet legal,
        GeneralIllnessTopUp topUp,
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
            var firstDayNumber = offsets[absence.Id] + (from.DayNumber - absence.StartDate.DayNumber) + 1;

            // Only where days 1 or 2 of the chain fall in this quincena: for anyone else the fingerprint does not change (spec 2026-12-13).
            var first = Max(from, period.StartDate);
            var toppedUp = absence.Type == AbsenceType.GeneralIllness
                && first <= to
                && offsets[absence.Id] + (first.DayNumber - absence.StartDate.DayNumber) + 1 <= 2;
            inputs.Add(new AbsenceInput(
                absence.Id.Value,
                absence.Type,
                from,
                to,
                firstDayNumber,
                previous.Ibc,
                previous.Days,
                previous.Source,
                toppedUp ? head.TopUpChoice.Resolve(topUp) : GeneralIllnessTopUp.None));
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
