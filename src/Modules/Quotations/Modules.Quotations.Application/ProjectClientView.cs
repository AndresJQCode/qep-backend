using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Arma lo que ve el cliente de una cotización con plan (spec 2026-12-15 de precio, CA-6). Función pura, como
/// <see cref="ProjectQuotationComposer"/>: la pantalla 5, el PDF y la página pública de la rebanada 6 salen de la misma, para que no
/// puedan decir cosas distintas. Sólo toma del plan lo que el cliente puede ver: texto, horas y precios según la vista, los hitos
/// con su IVA y los totales; nunca tarifas, sugerido, roles, comentarios, lo que pidió el cliente, el estimador ni los tipos de servicio.
/// </summary>
public static class ProjectClientView
{
    public static ProjectClientViewDto Build(
        Quotation quotation, string tenantName, string? customerName, ProjectMilestoneAmounts amounts)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        ArgumentNullException.ThrowIfNull(amounts);
        var plan = quotation.ProjectPlan
            ?? throw new InvalidOperationException("Only a quotation with a project plan has a client view.");
        var pricing = quotation.ProjectPricing;
        var settings = pricing?.ClientView ?? ProjectClientViewSettings.Default;
        var totals = ProjectPricingTotals.Of(plan, pricing, quotation.ChargesVat && quotation.ItemizesTax);

        ProjectClientItemDto ItemOf(ProjectPlanItem item) =>
            new(item.Id, item.Text, item.Detail, settings.ShowHours ? item.Estimates.Sum(estimate => estimate.Hours) : null);

        var phases = plan.Scope.Phases
            .Select(phase => new ProjectClientPhaseDto(
                phase.Id,
                phase.Name,
                phase.Optional,
                // El precio de una fase opcional viaja siempre: el cliente lo necesita para aceptarla (D-10).
                settings.ShowPhasePrices || phase.Optional ? phase.Price : null,
                settings.ShowHours ? phase.Items.Sum(item => item.Estimates.Sum(estimate => estimate.Hours)) : null,
                [.. phase.Items.Select(ItemOf)]))
            .ToList();
        var phaseNames = plan.Scope.Phases.ToDictionary(phase => phase.Id, phase => phase.Name);
        var milestones = (pricing?.Milestones ?? [])
            .Select((milestone, index) => new ProjectClientMilestoneDto(
                milestone.Id,
                milestone.Name,
                milestone.Trigger.ToString(),
                milestone.PhaseId is { } phaseId ? phaseNames.GetValueOrDefault(phaseId) : null,
                milestone.Date,
                amounts.Milestones[index].Base,
                amounts.Milestones[index].TaxAmount,
                amounts.Milestones[index].Base + amounts.Milestones[index].TaxAmount))
            .ToList();
        var support = pricing?.Support ?? new ProjectSupport(0, null, null);

        return new ProjectClientViewDto(
            quotation.Id.Value,
            quotation.QuotationNumber,
            plan.Name,
            tenantName,
            customerName,
            quotation.ValidUntil,
            quotation.Currency,
            (pricing?.Mode ?? ProjectPricingMode.PerPhase).ToString(),
            (pricing?.BillingMode ?? ProjectBillingMode.Fixed).ToString(),
            phases,
            [.. plan.Scope.Items.Select(ItemOf)],
            plan.Scope.Assumptions,
            plan.Scope.Exclusions,
            milestones,
            new ProjectClientSupportDto(support.Days, support.Price, amounts.Support?.TaxAmount ?? 0m),
            new ProjectClientTotalsDto(totals.Base, totals.Tax, totals.Base + totals.Tax, totals.TotalWithOptional),
            new ProjectClientViewSettingsDto(settings.ShowPhasePrices, settings.ShowHours),
            quotation.Version);
    }
}
