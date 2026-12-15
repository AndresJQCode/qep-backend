using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>Arma la vista del cliente con lo que <see cref="ProjectClientView.Build"/> no lee: el nombre del cliente y el de la
/// empresa. Lo comparten leerla, cambiarla y el PDF, para que los tres digan lo mismo.</summary>
internal static class ProjectClientViews
{
    public static async Task<ProjectClientViewDto> ComposeAsync(
        Quotation quotation,
        Guid tenantId,
        IQuotationCustomerLookup customers,
        ITenantDirectory tenantDirectory,
        CancellationToken cancellationToken)
    {
        var names = await customers.FindNamesAsync(tenantId, [quotation.ClientId], cancellationToken);
        var tenantName = await tenantDirectory.GetDisplayNameAsync(new TenantId(tenantId), cancellationToken);
        return ProjectClientView.Build(quotation, tenantName ?? string.Empty, names.GetValueOrDefault(quotation.ClientId), AmountsOf(quotation));
    }

    /// <summary>Lo que cobra cada hito, con el IVA de la empresa del documento. Una aprobada devuelve lo que congeló al aprobar (con el
    /// hito de cada fase opcional aceptada al final) y no recalcula; las demás, el reparto del precio, sin opcionales.</summary>
    public static ProjectMilestoneAmounts AmountsOf(Quotation quotation) =>
        quotation.ProjectApproval is { } approval
            ? new ProjectMilestoneAmounts(
                [.. approval.Milestones.Select(milestone => new ProjectMilestoneAmount(
                    milestone.Id, milestone.Base, milestone.TaxableBase, milestone.ExemptBase, milestone.TaxAmount))],
                approval.Support)
            : quotation.ProjectPricing is { } pricing
                ? ProjectMilestoneAllocation.Allocate(
                    quotation.ProjectPlan!, pricing, new HashSet<Guid>(), quotation.ChargesVat && quotation.ItemizesTax)
                : new ProjectMilestoneAmounts([], null);
}
