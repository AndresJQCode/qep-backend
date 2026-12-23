using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>Tarjeta 575, D-3: el proyecto que nació de una cotización, para el detalle de la cotización de proyecto. Quotations no
/// referencia Projects: este adaptador del composition root lee el repositorio de proyectos, que ya filtra por tenant, así que un
/// proyecto de otra empresa no llega aunque tenga el mismo <c>quotationId</c>. Mismo criterio que <see cref="ProjectRoleDirectory"/>.</summary>
internal sealed class QuotationProjectLookup(IProjectRepository projects) : IQuotationProjectLookup
{
    public Task<Guid?> FindProjectIdAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken) =>
        projects.FindIdForQuotationAsync(tenantId, quotationId, cancellationToken);
}
