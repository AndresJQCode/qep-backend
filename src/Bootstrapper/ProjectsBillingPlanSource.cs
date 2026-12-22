using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using ProjectsBillingMode = Modules.Projects.Domain.ProjectBillingMode;
using ProjectsMilestoneTrigger = Modules.Projects.Domain.ProjectMilestoneTrigger;
using QuotationsBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using QuotationsMilestoneTrigger = Modules.Quotations.Domain.ProjectMilestoneTrigger;

namespace Bootstrapper;

/// <summary>
/// El plan de cobro congelado de una cotización de proyecto, visto desde Projects (spec 2026-12-22, tarjeta 631). Vive acá y no en ninguno
/// de los dos módulos, mismo criterio que <see cref="ProjectsCustomerLookup"/>: Projects no referencia Quotations y el composition root
/// es el único lugar donde ese cruce es legítimo. Es una proyección tipada de <c>QuotationsDbContext</c> (LINQ sobre el modelo, no SQL por
/// nombre de columna: si se renombra una propiedad del modelo, no compila) y sin rastreo.
///
/// <b>No calcula montos.</b> Los hitos y el soporte salen de <c>ProjectApproval</c>, que <c>Quotation.ApproveProject</c> congeló al aprobar;
/// nunca de <c>ProjectPricing.Milestones</c> ni de <c>ProjectMilestoneAllocation.Allocate</c>, que no garantizan lo congelado. De
/// <c>ProjectPricing</c> sólo sale la forma de cobro, que la aprobación no guarda. No carga las líneas ni las partes de la cotización.
/// </summary>
internal sealed class ProjectsBillingPlanSource(QuotationsDbContext quotations) : IProjectsBillingPlanSource
{
    public async Task<ProjectsBillingPlan?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var id = new QuotationId(quotationId);
        var row = await quotations.Quotations.AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && quotation.Id == id && quotation.DeletedAt == null)
            .Select(quotation => new Row(quotation.Currency, quotation.ProjectPricing, quotation.ProjectApproval))
            .SingleOrDefaultAsync(cancellationToken);
        if (row is not { Pricing: { } pricing, Approval: { } approval })
        {
            return null;
        }

        return new ProjectsBillingPlan(
            ModeOf(pricing.BillingMode),
            row.Currency,
            approval.Milestones.Select(MilestoneOf).ToList(),
            approval.Support is null ? null : AmountsOf(approval.Support.Base, approval.Support.TaxableBase, approval.Support.ExemptBase, approval.Support.TaxAmount));
    }

    // Por nombre, nunca por número. Un valor nuevo en el enum de Quotations cae en el último brazo y lanza en ejecución (no en compilación): hay que traducirlo aquí.
    private static ProjectsBillingMode ModeOf(QuotationsBillingMode mode) => mode switch
    {
        QuotationsBillingMode.Fixed => ProjectsBillingMode.Fixed,
        QuotationsBillingMode.Executed => ProjectsBillingMode.Executed,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown billing mode."),
    };

    // Por nombre, nunca por ToString, Enum.Parse ni número. Un renombre en Quotations no compila hasta que se ajuste aquí (y el JSON no cambia);
    // un valor nuevo cae en el último brazo y lanza en ejecución: no se inventa un disparador. Internal para probarlo sin base de datos.
    internal static ProjectsMilestoneTrigger TriggerOf(QuotationsMilestoneTrigger trigger) => trigger switch
    {
        QuotationsMilestoneTrigger.Approval => ProjectsMilestoneTrigger.Approval,
        QuotationsMilestoneTrigger.PhaseDelivery => ProjectsMilestoneTrigger.PhaseDelivery,
        QuotationsMilestoneTrigger.Closing => ProjectsMilestoneTrigger.Closing,
        QuotationsMilestoneTrigger.Date => ProjectsMilestoneTrigger.Date,
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "Unknown milestone trigger."),
    };

    private static ProjectsBillingMilestone MilestoneOf(ProjectApprovedMilestone milestone) => new(
        milestone.Id,
        milestone.Name,
        TriggerOf(milestone.Trigger),
        milestone.PhaseId,
        milestone.Date,
        milestone.Unit == ProjectMilestoneUnit.Percent ? milestone.Amount : null,
        AmountsOf(milestone.Base, milestone.TaxableBase, milestone.ExemptBase, milestone.TaxAmount));

    private static ProjectsBillingAmounts AmountsOf(decimal amount, decimal taxableBase, decimal exemptBase, decimal taxAmount) =>
        new(amount, taxableBase, exemptBase, taxAmount);

    private sealed record Row(string Currency, ProjectPricing? Pricing, ProjectApproval? Approval);
}
