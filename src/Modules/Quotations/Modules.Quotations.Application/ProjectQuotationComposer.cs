using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Arma la cotización de proyecto con plan como la pantalla la dibuja (spec 2026-12-15 §2): cabecera con los nombres ya resueltos,
/// avance, huecos, acciones y, sólo para quien gestiona, el <c>pricing</c>. Una llamada a cada puerto por documento, para que
/// la pantalla no pida cliente, miembros y roles por separado. Público porque el composition root lo registra.
/// </summary>
public sealed class ProjectQuotationComposer(
    IQuotationCustomerLookup customers,
    IQuotationAdvisorLookup advisors,
    IProjectRoleDirectory roles,
    ITenantModules tenantModules,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IQuotationCompanyLookup companies,
    IQuotationProjectLookup projects,
    IProjectApprovalLinkRepository links,
    ITenantClock tenantClock)
{
    public async Task<ProjectQuotationDto> ComposeAsync(
        Guid tenantId, Quotation quotation, CancellationToken cancellationToken)
    {
        var plan = quotation.ProjectPlan
            ?? throw new InvalidOperationException("Only a quotation with a project plan can be composed.");
        // Una sola consulta al cliente: el nombre es el mismo que da FindNamesAsync (customer.Name) y el correo es al que saldrá el envío,
        // nulo si no hay o es sólo espacios, la misma condición de SendProjectQuotationHandler.
        var customer = await customers.FindAsync(tenantId, quotation.ClientId, cancellationToken);
        Guid[] recordedBy = quotation.ProjectApproval?.RecordedBy is { } recorder ? [recorder] : [];
        var people = await advisors.FindAsync(
            tenantId,
            [.. new[] { quotation.AdvisorId.Value, plan.EstimatorMemberId }.Concat(recordedBy).Distinct()],
            cancellationToken);
        var catalog = await roles.ListAsync(tenantId, cancellationToken);
        var tasksAvailable = await ProjectTaskAvailability.IsAvailableAsync(tenantModules, tenantId, cancellationToken);
        var canManage = ProjectQuotationAccess.CanSeePricing(executionContext);
        var isEstimator = await membershipDirectory.FindActiveMembershipIdAsync(
            executionContext.SubjectId, tenantId, cancellationToken) == plan.EstimatorMemberId;
        var company = canManage && quotation.BillingAccount is { } account
            ? await companies.FindAsync(tenantId, account.CompanyId, cancellationToken)
            : null;
        // El proyecto es un hecho de Projects: se pregunta siempre, sin mirar el estado de la cotización, para que el enlace siga si éste cambia.
        var projectId = await projects.FindProjectIdAsync(tenantId, quotation.Id.Value, cancellationToken);
        var views = (await links.ListViewsAsync(tenantId, [quotation.Id], cancellationToken)).GetValueOrDefault(quotation.Id.Value);
        // El «hoy» del detalle lo pone el compositor, con el calendario de la empresa: así ningún handler puede olvidarlo ni pasar uno en UTC.
        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);

        return new ProjectQuotationDto(
            quotation.Id.Value,
            quotation.QuotationNumber,
            plan.Name,
            quotation.ClientId,
            customer?.Name,
            plan.ClientRequest,
            quotation.AdvisorId.Value,
            people.GetValueOrDefault(quotation.AdvisorId.Value)?.Label,
            plan.EstimatorMemberId,
            people.GetValueOrDefault(plan.EstimatorMemberId)?.Label,
            plan.PromisedOn,
            plan.Stage.ToString(),
            quotation.Status.ToString(),
            ToDto(plan.Scope),
            canManage ? PricingOf(quotation, catalog, company) : null,
            ProgressOf(plan.Scope, catalog),
            MissingOf(quotation),
            ProjectQuotationActions.For(quotation, canManage, isEstimator),
            tasksAvailable,
            quotation.CreatedAt,
            quotation.UpdatedAt,
            quotation.Version,
            quotation.IsPastValidity(calendar.Today),
            tasksAvailable ? plan.EstimationTaskId : null,
            ApprovalOf(quotation, people),
            quotation.SentAt,
            customer?.DeliveryEmail,
            projectId,
            ProjectClientResponseDto.From(quotation.ActiveProjectClientResponse()),
            views?.FirstViewedAt,
            views?.LastViewedAt);
    }

    // La aprobación viaja a todo lector y sin montos (los congelados van en pricing, sólo para quien gestiona).
    private static ProjectQuotationApprovalDto? ApprovalOf(
        Quotation quotation, IReadOnlyDictionary<Guid, QuotationAdvisor> people) =>
        quotation.ProjectApproval is { } approval
            ? new ProjectQuotationApprovalDto(
                approval.ApprovedOn,
                approval.Channel.ToString(),
                approval.RecordedBy,
                approval.RecordedBy is { } recorder ? people.GetValueOrDefault(recorder)?.Label : null,
                approval.AcceptedOptionalPhaseIds)
            : null;

    /// <summary>
    /// El precio que quedaría (o el guardado) de una cotización, sin armar el resto del detalle: lo que devuelve la vista previa
    /// (spec 2026-12-15 de precio, CA-4). Es la misma <see cref="PricingOf"/> que usa el detalle, así que la vista previa y el guardado
    /// dan lo mismo campo a campo.
    /// </summary>
    public async Task<ProjectPlanPricingDto> ComposePricingAsync(
        Guid tenantId, Quotation quotation, CancellationToken cancellationToken)
    {
        var catalog = await roles.ListAsync(tenantId, cancellationToken);
        var company = quotation.BillingAccount is { } account
            ? await companies.FindAsync(tenantId, account.CompanyId, cancellationToken)
            : null;
        return PricingOf(quotation, catalog, company);
    }

    /// <summary>Las filas de una página, con una llamada a cada puerto para toda la página (no una por fila).</summary>
    public async Task<IReadOnlyList<ProjectQuotationListItemDto>> ComposeRowsAsync(
        Guid tenantId, IReadOnlyList<Quotation> quotations, DateOnly today, CancellationToken cancellationToken)
    {
        if (quotations.Count == 0)
        {
            return [];
        }

        var clientNames = await customers.FindNamesAsync(
            tenantId, [.. quotations.Select(quotation => quotation.ClientId).Distinct()], cancellationToken);
        var leads = await advisors.FindAsync(
            tenantId, [.. quotations.Select(quotation => quotation.AdvisorId.Value).Distinct()], cancellationToken);
        var catalog = await roles.ListAsync(tenantId, cancellationToken);
        var canManage = ProjectQuotationAccess.CanSeePricing(executionContext);
        var views = await links.ListViewsAsync(
            tenantId, [.. quotations.Select(quotation => quotation.Id)], cancellationToken);

        return
        [
            .. quotations.Select(quotation =>
            {
                var plan = quotation.ProjectPlan!;
                var opened = views.GetValueOrDefault(quotation.Id.Value);
                return new ProjectQuotationListItemDto(
                    quotation.Id.Value,
                    quotation.QuotationNumber,
                    plan.Name,
                    quotation.ClientId,
                    clientNames.GetValueOrDefault(quotation.ClientId),
                    quotation.AdvisorId.Value,
                    leads.GetValueOrDefault(quotation.AdvisorId.Value)?.Label,
                    plan.Stage.ToString(),
                    quotation.Status.ToString(),
                    plan.PromisedOn,
                    quotation.CreatedAt,
                    ProgressOf(plan.Scope, catalog),
                    canManage ? ListPricingOf(plan.Scope, quotation.ProjectPricing, catalog, quotation.Currency) : null,
                    quotation.Version,
                    canManage && quotation.HasProjectPrice() ? ListTotalOf(quotation) : null,
                    quotation.SentAt,
                    quotation.ValidUntil,
                    quotation.IsProjectOverdue(today),
                    quotation.IsPastValidity(today),
                    ProjectClientResponseDto.From(quotation.ActiveProjectClientResponse()),
                    opened?.FirstViewedAt,
                    opened?.LastViewedAt);
            })
        ];
    }

    // Base más IVA: el mismo número que `pricing.totals.total` del detalle.
    private static ProjectQuotationAmountDto ListTotalOf(Quotation quotation)
    {
        var totals = ProjectPricingTotals.Of(quotation);
        return new ProjectQuotationAmountDto(totals.Base + totals.Tax, quotation.Currency);
    }

    private static ProjectPlanScopeDto ToDto(ProjectPlanScope scope) =>
        new(
            [.. scope.Phases.Select(phase => new ProjectPlanPhaseDto(
                phase.Id, phase.Name, phase.Optional, [.. phase.Items.Select(ToDto)], phase.DurationBusinessDays))],
            [.. scope.Items.Select(ToDto)],
            scope.Assumptions,
            scope.Exclusions);

    private static ProjectPlanItemDto ToDto(ProjectPlanItem item) =>
        new(
            item.Id,
            item.Text,
            item.Detail,
            [.. item.Estimates.Select(estimate => new ProjectPlanEstimateDto(estimate.RoleId, estimate.Hours))]);

    private static ProjectPlanProgressDto ProgressOf(ProjectPlanScope scope, IReadOnlyList<ProjectRoleFacts> catalog)
    {
        var progress = scope.Progress();
        return new ProjectPlanProgressDto(
            progress.Phases,
            progress.Items,
            progress.Hours,
            [.. InRoleOrder(progress.HoursByRole, catalog)
                .Select(role => new ProjectPlanRoleHoursDto(role.RoleId, CatalogNameOf(role.RoleId, catalog), role.Hours))],
            progress.ItemsWithoutEstimate);
    }

    // Lo que falta: en estimación, el alcance; en precio y en lista, el precio (spec 2026-12-15 de precio, D-8).
    private static List<ProjectPlanGapDto> MissingOf(Quotation quotation)
    {
        var plan = quotation.ProjectPlan!;
        return plan.Stage == ProjectQuotationStage.Estimating
            ? [.. plan.Scope.Gaps().Select(gap => new ProjectPlanGapDto(gap.Code.ToString(), gap.PhaseId, gap.Count))]
            : [.. quotation.ProjectPricingGaps().Select(gap => new ProjectPlanGapDto(gap.Code.ToString(), gap.PhaseId, gap.Count))];
    }

    // Sólo quien gestiona: la tarifa (la congelada, y la de la configuración mientras no haya precio guardado), el sugerido por rol,
    // por fase, por ítem y en total, y por id lo que le pone el líder, más el plan de pagos y los totales.
    private static ProjectPlanPricingDto PricingOf(
        Quotation quotation, IReadOnlyList<ProjectRoleFacts> catalog, QuotationCompanyRef? company)
    {
        var plan = quotation.ProjectPlan!;
        var scope = plan.Scope;
        var pricing = quotation.ProjectPricing;
        var frozen = pricing?.Rates.ToDictionary(rate => rate.RoleId) ?? [];

        // Un rol con horas que no está en la foto (posible tras devolver a estimación) toma la tarifa de la configuración en la moneda de la cotización hasta el
        // próximo guardado.
        decimal RateOf(Guid roleId) => RateFor(roleId, frozen, catalog, quotation.Currency) ?? 0m;
        bool MissingOf(Guid roleId) => RateFor(roleId, frozen, catalog, quotation.Currency) is null;
        string NameOf(Guid roleId) =>
            frozen.TryGetValue(roleId, out var photo) ? photo.Name : CatalogNameOf(roleId, catalog);

        var hoursByRole = InRoleOrder(scope.Progress().HoursByRole, catalog).ToList();
        var rates = hoursByRole
            .Select(role => new ProjectRoleRateDto(
                role.RoleId, NameOf(role.RoleId), RateOf(role.RoleId), role.Hours, Suggested(role.Hours, RateOf(role.RoleId)),
                MissingOf(role.RoleId)))
            .ToList();
        var rateMap = hoursByRole.ToDictionary(role => role.RoleId, role => RateOf(role.RoleId));
        var phases = scope.Phases
            .Select(phase =>
            {
                var byRole = phase.Items
                    .SelectMany(item => item.Estimates)
                    .GroupBy(estimate => estimate.RoleId)
                    .Select(group => (RoleId: group.Key, Hours: group.Sum(estimate => estimate.Hours)))
                    .ToList();
                return new ProjectPhasePricingDto(
                    phase.Id,
                    phase.Optional,
                    byRole.Sum(role => role.Hours),
                    byRole.Sum(role => Suggested(role.Hours, RateOf(role.RoleId))),
                    phase.Price);
            })
            .ToList();
        var items = scope.Phases.SelectMany(phase => phase.Items).Concat(scope.Items)
            .Select(item => new ProjectItemPricingDto(
                item.Id,
                item.ServiceTypeId,
                item.Value,
                item.Estimates.Sum(estimate => estimate.Hours),
                ProjectPricingMath.SuggestedOf(item, rateMap)))
            .ToList();
        var suggestedTotal = SuggestedTotalOf(scope, pricing, catalog, quotation.Currency);

        // Una aprobada sale de la foto que congeló al aprobar (spec 2026-12-15 de aprobación): no se recalcula nada, ni con el catálogo
        // ni con el reparto. Las demás, del reparto del precio que quedaría.
        var approval = quotation.ProjectApproval;
        var amounts = quotation.AllocateProjectMilestones();
        // Una sola proyección para las dos fuentes de la definición del hito: la foto congelada o el plan de pagos guardado.
        var definitions = approval is not null
            ? approval.Milestones.Select(milestone => (
                milestone.Id, milestone.Name, milestone.Trigger, milestone.PhaseId, milestone.Date, milestone.Unit, milestone.Amount))
            : (pricing?.Milestones ?? []).Select(milestone => (
                milestone.Id, milestone.Name, milestone.Trigger, milestone.PhaseId, milestone.Date, milestone.Unit, milestone.Amount));
        var milestones = definitions
            .Select((milestone, index) => new ProjectMilestonePricingDto(
                milestone.Id,
                milestone.Name,
                milestone.Trigger.ToString(),
                milestone.PhaseId,
                milestone.Date,
                milestone.Unit.ToString(),
                milestone.Amount,
                amounts.Milestones[index].Base,
                amounts.Milestones[index].TaxableBase,
                amounts.Milestones[index].ExemptBase,
                amounts.Milestones[index].TaxAmount))
            .ToList();
        var support = pricing?.Support ?? new ProjectSupport(0, null, null);
        var billing = quotation.BillingAccount is { } account
            ? QuotationResponseComposer.ToBillingResponse(
                new QuotationBillingAccountDto(
                    account.CompanyId, account.BankName, account.AccountNumber, account.Currency, account.Country, account.CityId,
                    account.ChargesVat),
                company)
            : null;

        return new ProjectPlanPricingDto(
            rates,
            suggestedTotal,
            phases,
            items,
            pricing?.Mode.ToString(),
            pricing?.GlobalPrice,
            pricing?.DefaultServiceTypeId,
            pricing?.BillingMode.ToString(),
            pricing?.CutDay,
            pricing?.AdvanceRequired ?? false,
            new ProjectSupportPricingDto(
                support.Days,
                support.Price,
                support.ServiceTypeId,
                amounts.Support is { } supportAmount
                    ? new ProjectMilestoneAmountDto(
                        supportAmount.Base, supportAmount.TaxableBase, supportAmount.ExemptBase, supportAmount.TaxAmount)
                    : null),
            milestones,
            billing,
            quotation.ValidUntil,
            quotation.Currency,
            TotalsOf(quotation, suggestedTotal));
    }

    private static ProjectPricingTotalsDto TotalsOf(Quotation quotation, decimal suggestedTotal)
    {
        var totals = ProjectPricingTotals.Of(quotation);
        return new ProjectPricingTotalsDto(
            totals.Base,
            totals.TaxableBase,
            totals.Base - totals.TaxableBase,
            totals.Tax,
            totals.Base + totals.Tax,
            totals.TotalWithOptional,
            suggestedTotal);
    }

    private static ProjectQuotationListPricingDto ListPricingOf(
        ProjectPlanScope scope, ProjectPricing? pricing, IReadOnlyList<ProjectRoleFacts> catalog, string currency)
    {
        var frozen = pricing?.Rates.ToDictionary(rate => rate.RoleId) ?? [];
        return new ProjectQuotationListPricingDto(
            SuggestedTotalOf(scope, pricing, catalog, currency),
            scope.Progress().HoursByRole.Any(role => RateFor(role.RoleId, frozen, catalog, currency) is null));
    }

    // El sugerido de todo el alcance: horas por rol por su tarifa (la congelada, o la de la configuración mientras no haya precio
    // guardado). La fila de la lista sólo necesita esto, sin armar el reparto de hitos ni los totales del precio.
    private static decimal SuggestedTotalOf(
        ProjectPlanScope scope, ProjectPricing? pricing, IReadOnlyList<ProjectRoleFacts> catalog, string currency)
    {
        var frozen = pricing?.Rates.ToDictionary(rate => rate.RoleId) ?? [];
        return scope.Progress().HoursByRole.Sum(role => Suggested(role.Hours, RateFor(role.RoleId, frozen, catalog, currency) ?? 0m));
    }

    // La congelada manda (se guardó en la moneda que tenía la cotización al guardar el precio, y guardar rechaza un 0 que nadie escribió en esa moneda);
    // si no la hay, la de la configuración EN la moneda de la cotización, o null si el rol no tiene una (spec 2026-12-22): sin conversión ni tarifa de
    // otra moneda de reemplazo.
    private static decimal? RateFor(
        Guid roleId, Dictionary<Guid, ProjectRoleRate> frozen, IReadOnlyList<ProjectRoleFacts> catalog, string currency) =>
        frozen.TryGetValue(roleId, out var photo) ? photo.HourlyRate : CatalogRateOf(roleId, catalog, currency);

    // El sugerido de un rol es horas por tarifa, a dos decimales y con el medio hacia arriba (D-19): el total es la suma de lo
    // que se ve, no de otro cálculo.
    private static decimal Suggested(decimal hours, decimal hourlyRate) => ProjectPricingMath.SuggestedOf(hours, hourlyRate);

    private static IEnumerable<ProjectPlanRoleHours> InRoleOrder(
        IReadOnlyList<ProjectPlanRoleHours> hoursByRole, IReadOnlyList<ProjectRoleFacts> catalog) =>
        hoursByRole.OrderBy(role => catalog.FirstOrDefault(fact => fact.Id == role.RoleId)?.Position ?? int.MaxValue);

    private static string CatalogNameOf(Guid roleId, IReadOnlyList<ProjectRoleFacts> catalog) =>
        catalog.FirstOrDefault(fact => fact.Id == roleId)?.Name ?? string.Empty;

    private static decimal? CatalogRateOf(Guid roleId, IReadOnlyList<ProjectRoleFacts> catalog, string currency) =>
        catalog.FirstOrDefault(fact => fact.Id == roleId)?.RateIn(currency);
}
