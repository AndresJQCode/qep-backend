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
        Quotation quotation, string tenantName, string? customerName)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        var amounts = quotation.AllocateProjectMilestones();
        var plan = quotation.ProjectPlan
            ?? throw new InvalidOperationException("Only a quotation with a project plan has a client view.");
        var pricing = quotation.ProjectPricing;
        var settings = pricing?.ClientView ?? ProjectClientViewSettings.Default;
        var totals = ProjectPricingTotals.Of(quotation);

        // Una aprobada se imprime desde la foto que congeló al aprobar (spec 2026-12-15 de aprobación, §2): sus hitos incluyen el de cada
        // fase opcional aceptada y esa fase deja de ser opcional; los totales ya suman lo congelado (ProjectPricingTotals.Of).
        var approval = quotation.ProjectApproval;
        var accepted = approval?.AcceptedOptionalPhaseIds.ToHashSet() ?? [];
        ProjectClientItemDto ItemOf(ProjectPlanItem item) =>
            new(item.Id, item.Text, item.Detail, settings.ShowHours ? item.Estimates.Sum(estimate => estimate.Hours) : null);

        var phases = plan.Scope.Phases
            .Select(phase => (Phase: phase, Optional: phase.Optional && !accepted.Contains(phase.Id)))
            .Select(entry => new ProjectClientPhaseDto(
                entry.Phase.Id,
                entry.Phase.Name,
                entry.Optional,
                // El precio de una fase opcional viaja siempre: el cliente lo necesita para aceptarla (D-10).
                settings.ShowPhasePrices || entry.Optional ? entry.Phase.Price : null,
                settings.ShowHours ? entry.Phase.Items.Sum(item => item.Estimates.Sum(estimate => estimate.Hours)) : null,
                [.. entry.Phase.Items.Select(ItemOf)],
                settings.ShowSchedule ? entry.Phase.DurationBusinessDays : null))
            .ToList();
        var phaseNames = plan.Scope.Phases.ToDictionary(phase => phase.Id, phase => phase.Name);

        // Los hitos y lo que cobran, de la foto si hay aprobación y del reparto del precio si no: una sola proyección para las dos.
        var milestoneFacts = approval is not null
            ? approval.Milestones.Select(milestone => (milestone.Id, milestone.Name, milestone.Trigger, milestone.PhaseId, milestone.Date))
            : (pricing?.Milestones ?? []).Select(milestone => (milestone.Id, milestone.Name, milestone.Trigger, milestone.PhaseId, milestone.Date));
        var milestones = milestoneFacts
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
            new ProjectClientTotalsDto(
                totals.Base, totals.Tax, totals.Base + totals.Tax, totals.TotalWithOptional,
                settings.ShowSchedule ? plan.Scope.TotalBusinessDays(accepted) : null),
            new ProjectClientViewSettingsDto(settings.ShowPhasePrices, settings.ShowHours, settings.ShowSchedule),
            quotation.Version);
    }
}
