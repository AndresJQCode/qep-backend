namespace Modules.Hr.Application;

/// <summary>
/// El par que repiten las escrituras de contrato frente a la nómina (spec 2026-12-11, 2026-12-12 y 2026-12-13): consultar los períodos
/// congelados y aplicar <see cref="AssignmentPayrollGuard"/>. Cerrar el contrato (terminar, convertir de tipo, desactivar) quita
/// días y mira las nóminas con resultado del empleado; agregarlos (alta, renovar, convertir a indefinido, reincorporar y convertir de
/// tipo cuando pasa del fin vigente) mira las nóminas de
/// la compañía, con o sin resultado suyo, porque se pagaron sin la persona. Ambos se llaman antes de mutar el agregado.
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

    /// <summary>
    /// Rechaza agregar días de contrato (<c>to</c> nulo es abierto) que alcanzan una nómina congelada de la compañía, con o sin
    /// resultado del empleado.
    /// </summary>
    public async Task EnsureExtendingFreeAsync(
        Guid tenantId, Guid companyId, DateOnly from, DateOnly? to, CancellationToken cancellationToken)
    {
        var frozen = await frozenPayroll.ListForCompaniesAsync(tenantId, [companyId], cancellationToken);
        AssignmentPayrollGuard.EnsureExtendingFree(frozen, companyId, (from, to));
    }
}
