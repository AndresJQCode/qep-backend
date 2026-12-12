namespace Modules.Hr.Application;

/// <summary>
/// El par que repiten las escrituras de contrato frente a la nómina (spec 2026-12-11 y 2026-12-12): consultar los períodos congelados
/// del empleado y aplicar <see cref="AssignmentPayrollGuard"/>. Cerrar el contrato (terminar, convertir de tipo, desactivar) quita
/// días; extenderlo (renovar, convertir a indefinido, reincorporar) los agrega. Ambos se llaman antes de mutar el agregado.
/// </summary>
public sealed class ContractPayrollGuard(IFrozenPayrollPeriods frozenPayroll)
{
    /// <summary>Rechaza cerrar el contrato si una nómina congelada ya pagó días desde <paramref name="firstDayNotCovered"/>.</summary>
    public async Task EnsureClosingFreeAsync(
        Guid tenantId, Guid employeeId, Guid companyId, DateOnly firstDayNotCovered, CancellationToken cancellationToken)
    {
        var frozen = await frozenPayroll.ListForEmployeeAsync(tenantId, employeeId, cancellationToken);
        AssignmentPayrollGuard.EnsureClosingFree(frozen, companyId, firstDayNotCovered);
    }

    /// <summary>Rechaza extender el contrato si los días agregados (<c>to</c> nulo es abierto) alcanzan una nómina congelada.</summary>
    public async Task EnsureExtendingFreeAsync(
        Guid tenantId, Guid employeeId, Guid companyId, DateOnly from, DateOnly? to, CancellationToken cancellationToken)
    {
        var frozen = await frozenPayroll.ListForEmployeeAsync(tenantId, employeeId, cancellationToken);
        AssignmentPayrollGuard.EnsureExtendingFree(frozen, companyId, (from, to));
    }
}
