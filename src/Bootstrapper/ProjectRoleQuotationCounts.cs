using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>Spec 2026-12-15 §2 (D-17): cuántas cotizaciones con plan no anuladas usan cada rol, para la columna «cotizaciones» de la
/// tabla de roles de Proyectos. Projects no referencia Quotations: este adaptador del composition root le pide el conteo al repositorio
/// de cotizaciones, que lo calcula con SQL sobre su propia tabla y filtra por tenant. Mismo criterio que
/// <see cref="ProjectRoleDirectory"/> en la otra dirección.</summary>
internal sealed class ProjectRoleQuotationCounts(IQuotationRepository quotations) : IProjectRoleQuotationCounts
{
    public Task<IReadOnlyDictionary<Guid, int>> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        quotations.CountProjectPlansByRoleAsync(tenantId, cancellationToken);
}
