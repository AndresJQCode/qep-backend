using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Application;

/// <summary>
/// El total de novedades de cada empleado en la quincena (<see cref="PayrollEmployeeRowDto.InputsTotal"/>): ingresos menos
/// deducciones capturados, cada línea redondeada al peso como la redondean <see cref="IncomeRule"/> y <see cref="DeductionRule"/>.
/// Sale de las capturas del período, que ya vienen cargadas con el agregado: no depende de la liquidación ni hace consultas.
/// </summary>
/// <remarks>
/// Las horas extra no suman: su valor lo da <see cref="OvertimeRule"/> con la entrada completa del motor (salario vigente, ingresos
/// del mes, jornada y factores legales), y no hay una valoración reutilizable sin duplicar la liquidación. Los recurrentes tampoco:
/// no son capturas de la quincena. Ambos quedan como decisión pendiente del owner
/// (docs/superpowers/specs/2026-12-04-payroll-inputs-total-design.md).
/// </remarks>
public static class PeriodInputsTotal
{
    /// <summary>Un total por cada empleado con al menos una captura; quien no tiene ninguna no aparece.</summary>
    /// <param name="overtime">El valor de las horas extra de cada empleado; quien no está aporta 0 por las suyas.</param>
    public static IReadOnlyDictionary<Guid, decimal> ByEmployee(
        IEnumerable<PeriodInput> inputs, IReadOnlyDictionary<Guid, decimal> overtime) => inputs
        .GroupBy(input => input.EmployeeId)
        .ToDictionary(group => group.Key, group => group.Sum(ValueOf) + overtime.GetValueOrDefault(group.Key));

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
