using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Application;

/// <summary>
/// El total de novedades de cada empleado en la quincena (<see cref="PayrollEmployeeRowDto.InputsTotal"/>): ingresos menos
/// deducciones capturados, cada línea redondeada al peso como la redondean <see cref="IncomeRule"/> y <see cref="DeductionRule"/>,
/// más el valor de sus horas extra. No hace consultas: las capturas ya vienen cargadas con el agregado y el valor de las horas sale de
/// <see cref="FromSaved"/> o de <see cref="FromPlan"/>.
/// </summary>
/// <remarks>
/// La fórmula de la hora no se repite acá: la da <see cref="PayrollEngine.ValueOvertime"/> (<see cref="OvertimeRule"/>), con la misma
/// entrada de la liquidación. Los recurrentes no suman: no son capturas de la quincena
/// (docs/superpowers/specs/2026-12-13-payroll-pending-design.md).
/// </remarks>
public static class PeriodInputsTotal
{
    /// <summary>Un total por cada empleado con al menos una captura; quien no tiene ninguna no aparece.</summary>
    /// <param name="overtime">El valor de las horas extra de cada empleado; quien no está aporta 0 por las suyas.</param>
    public static IReadOnlyDictionary<Guid, decimal> ByEmployee(
        IEnumerable<PeriodInput> inputs, IReadOnlyDictionary<Guid, decimal> overtime) => inputs
        .GroupBy(input => input.EmployeeId)
        .ToDictionary(group => group.Key, group => group.Sum(ValueOf) + overtime.GetValueOrDefault(group.Key));

    /// <summary>El valor de las horas que quedó guardado en la última liquidación: la suma de sus líneas de horas extra.</summary>
    public static IReadOnlyDictionary<Guid, decimal> FromSaved(IEnumerable<EmployeeResult> results) => results.ToDictionary(
        result => result.EmployeeId,
        result => result.Liquidation.Lines
            .Where(line => line.Code.StartsWith(OvertimeRule.CodePrefix, StringComparison.Ordinal))
            .Sum(line => line.Amount));

    /// <summary>
    /// El valor de las horas con lo de hoy, para cada liquidable del plan. Un bloqueado o excluido no tiene entrada del motor, así que
    /// no aparece.
    /// </summary>
    public static IReadOnlyDictionary<Guid, decimal> FromPlan(LiquidationPlan plan) => plan.Liquidable
        .Where(planned => planned.Input.Overtime.Count > 0)
        .ToDictionary(planned => planned.Source.EmployeeId, planned => PayrollEngine.ValueOvertime(planned.Input).Total);

    /// <summary>El total del empleado, o nulo si no tiene capturas en la quincena (igual que <c>HasInputs</c> en falso).</summary>
    public static decimal? Of(IReadOnlyDictionary<Guid, decimal> totals, Guid employeeId) =>
        totals.TryGetValue(employeeId, out var total) ? total : null;

    private static decimal ValueOf(PeriodInput input) => input.Kind switch
    {
        ConceptKind.Income => PayrollRounding.ToPeso(input.Amount ?? 0m),
        ConceptKind.Deduction => -PayrollRounding.ToPeso(input.Amount ?? 0m),
        _ => 0m,
    };
}
