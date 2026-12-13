using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// La regla de nómina de editar y eliminar registros con fecha (cargo y lugar, spec 2026-11-26; salario, spec 2026-11-28): un
/// registro rige desde su fecha hasta el día anterior al siguiente, o hasta el fin del contrato (sin fin, abierto). Se rechaza el
/// cambio que alcanza una nómina congelada de la empresa del contrato. Las altas se rechazan si su fecha cae dentro de una.
/// </summary>
internal static class AssignmentPayrollGuard
{
    /// <summary>Los días que rige <paramref name="record"/> dentro de <paramref name="contract"/>; <c>To</c> nulo es abierto.</summary>
    public static (DateOnly From, DateOnly? To) RangeOf(EmploymentContract contract, AssignmentRecord record) =>
        RangeOf(contract.Assignments, contract.EndDate, record);

    /// <summary>Los días que rige el salario <paramref name="record"/> dentro de <paramref name="contract"/>.</summary>
    public static (DateOnly From, DateOnly? To) RangeOf(EmploymentContract contract, SalaryRecord record) =>
        RangeOf(contract.Salaries, contract.EndDate, record);

    private static (DateOnly From, DateOnly? To) RangeOf<T>(IReadOnlyList<T> records, DateOnly? contractEnd, T record)
        where T : IEffectiveDated
    {
        var next = records
            .Where(candidate => candidate.EffectiveDate > record.EffectiveDate)
            .MinBy(candidate => candidate.EffectiveDate);
        return (record.EffectiveDate, next is null ? contractEnd : next.EffectiveDate.AddDays(-1));
    }

    /// <summary>
    /// El contrato está activo y los días <paramref name="range"/> no alcanzan una nómina congelada. <paramref name="frozen"/> nulo es
    /// que no se consultó la nómina, así que nada se edita.
    /// </summary>
    public static bool CanEdit(
        EmploymentContract contract, IReadOnlyList<FrozenPayrollPeriod>? frozen, (DateOnly From, DateOnly? To) range) =>
        frozen is not null
        && contract.Status == ContractStatus.Active
        && !Reaches(frozen, contract.CompanyId, range.From, range.To);

    /// <summary>
    /// El rango que alcanza una reescritura ya aplicada: desde la menor entre la fecha vieja y la nueva hasta el fin del rango del
    /// registro reescrito. El fin no depende de la fecha, porque el siguiente no cambia.
    /// </summary>
    public static (DateOnly From, DateOnly? To) RewriteRange(DateOnly oldDate, EmploymentContract contract, AssignmentRecord rewritten)
    {
        var range = RangeOf(contract, rewritten);
        return (oldDate < rewritten.EffectiveDate ? oldDate : rewritten.EffectiveDate, range.To);
    }

    public static bool Reaches(IReadOnlyList<FrozenPayrollPeriod> frozen, Guid companyId, DateOnly from, DateOnly? to) =>
        frozen.Any(period => period.CompanyId == companyId
            && period.StartDate <= (to ?? DateOnly.MaxValue)
            && period.EndDate >= from);

    /// <param name="errorCode">El código del registro que se cambia: <see cref="HrErrorCodes.AssignmentUsedByPayroll"/> por defecto.</param>
    public static void EnsureFree(
        IReadOnlyList<FrozenPayrollPeriod> frozen,
        Guid companyId,
        (DateOnly From, DateOnly? To) range,
        string errorCode = HrErrorCodes.AssignmentUsedByPayroll)
    {
        if (Reaches(frozen, companyId, range.From, range.To))
        {
            throw new HrDomainException(
                errorCode,
                "The change reaches days of an approved or closed payroll period; reopen the period first.");
        }
    }

    /// <summary>
    /// Cerrar el contrato (terminar, convertir, desactivar) quita los días desde <paramref name="firstDayNotCovered"/> en adelante. El
    /// rango es abierto porque el contrato que se cierra es el último del empleado: ningún período posterior con resultado suyo en esa
    /// compañía puede venir de otro contrato. Se llama antes de mutar el agregado.
    /// </summary>
    public static void EnsureClosingFree(IReadOnlyList<FrozenPayrollPeriod> frozen, Guid companyId, DateOnly firstDayNotCovered) =>
        EnsureFree(frozen, companyId, (firstDayNotCovered, null), HrErrorCodes.ContractUsedByPayroll);

    /// <summary>
    /// Agregar días de contrato (<paramref name="addedDays"/>: alta, renovar, convertir a indefinido, reincorporar, convertir de tipo
    /// pasando el fin vigente) se rechaza si alcanzan una nómina congelada de la compañía: esa quincena ya se pagó sin esos días, sea
    /// que calculó al empleado como retirado o que ni siquiera tiene un resultado suyo. Se llama antes de mutar el agregado.
    /// </summary>
    public static void EnsureExtendingFree(
        IReadOnlyList<FrozenPayrollPeriod> frozen, Guid companyId, (DateOnly From, DateOnly? To) addedDays) =>
        EnsureFree(frozen, companyId, addedDays, HrErrorCodes.ContractUsedByPayroll);

    /// <summary>
    /// Un alta ya aplicada rige desde su fecha hasta el día anterior al siguiente registro, o hasta el fin del contrato: si ese rango
    /// alcanza una nómina congelada, cambia lo que ella calculó y se rechaza.
    /// </summary>
    public static void EnsureAddedFree(IReadOnlyList<FrozenPayrollPeriod> frozen, EmploymentContract contract, SalaryRecord added) =>
        EnsureFree(frozen, contract.CompanyId, RangeOf(contract, added), HrErrorCodes.SalaryUsedByPayroll);

    /// <inheritdoc cref="EnsureAddedFree(IReadOnlyList{FrozenPayrollPeriod}, EmploymentContract, SalaryRecord)"/>
    public static void EnsureAddedFree(IReadOnlyList<FrozenPayrollPeriod> frozen, EmploymentContract contract, AssignmentRecord added) =>
        EnsureFree(frozen, contract.CompanyId, RangeOf(contract, added), HrErrorCodes.AssignmentUsedByPayroll);
}
