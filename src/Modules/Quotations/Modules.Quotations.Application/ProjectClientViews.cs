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
        return ProjectClientView.Build(quotation, tenantName ?? string.Empty, names.GetValueOrDefault(quotation.ClientId));
    }

    /// <summary>Los totales de una aprobada: la base, la gravada y el IVA son la suma de lo congelado en cada hito y en el soporte (las
    /// fases opcionales aceptadas suman con su hito); «con opcionales» no cambia, porque ya contaba todas.</summary>
    public static ProjectTotalsFacts FrozenTotals(ProjectTotalsFacts totals, ProjectMilestoneAmounts amounts)
    {
        var parts = amounts.Milestones.Concat(amounts.Support is { } support ? [support] : []).ToList();
        return totals with
        {
            Base = parts.Sum(part => part.Base),
            TaxableBase = parts.Sum(part => part.TaxableBase),
            Tax = parts.Sum(part => part.TaxAmount)
        };
    }
}
