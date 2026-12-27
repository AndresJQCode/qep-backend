using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/charges/drafts</c> (spec 2026-12-23, tarjeta 650): hasta qué fecha, inclusiva, se recogen las horas.</summary>
public sealed record CreateProjectChargeDraftRequest(DateOnly? Through);

public sealed record CreateProjectChargeDraftCommand(Guid TenantId, Guid ProjectId, CreateProjectChargeDraftRequest Request)
    : ICommand<ProjectChargeDetailDto>;

public sealed record GetProjectChargeQuery(Guid TenantId, Guid ProjectId, Guid ChargeId) : IQuery<ProjectChargeDetailDto>;

public sealed class CreateProjectChargeDraftValidator : AbstractValidator<CreateProjectChargeDraftRequest>
{
    // Sin piso, una fecha como el año 1 hace que el cálculo del corte se salga del rango de DateOnly (500).
    private static readonly DateOnly Earliest = new(2000, 1, 1);

    public CreateProjectChargeDraftValidator() =>
        RuleFor(request => request.Through)
            .NotNull().WithMessage("Elige hasta qué fecha se cobran las horas.")
            .GreaterThanOrEqualTo(Earliest).WithMessage("La fecha no puede ser anterior al 1 de enero de 2000.");
}

/// <summary>
/// Crea el borrador de cobro por horas (spec 2026-12-23, tarjeta 650). Orden: permiso de cobros (403), <c>through</c> presente (422), proyecto 404,
/// proyecto por cotización (422 <c>mode_invalid</c>), <c>through</c> posterior a hoy en la zona de la empresa (422 <c>validation.failed</c>), sin
/// empresa que factura (422 <c>company_required</c>) y, en <see cref="ProjectChargeWriter.CreateDraftAsync"/> ya bajo el candado del consecutivo,
/// un borrador abierto (409 <c>draft_open</c>) o ninguna hora que cobrar (422 <c>nothing_to_bill</c>). Funciona con el proyecto pausado, como
/// marcar un hito. No pide <c>If-Match</c>; una hora que cambia en ese instante da 412.
/// </summary>
public sealed class CreateProjectChargeDraftHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settingsRepository,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer,
    ProjectChargeDetailComposer detailComposer,
    IValidator<CreateProjectChargeDraftRequest> validator)
    : ICommandHandler<CreateProjectChargeDraftCommand, ProjectChargeDetailDto>
{
    public async Task<ProjectChargeDetailDto> HandleAsync(CreateProjectChargeDraftCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        if (plan.BillingMode != ProjectBillingMode.Executed)
        {
            throw ProjectWriteRules.ChargeModeInvalid();
        }

        var through = command.Request.Through!.Value;
        if (through > (await tenantClock.GetAsync(command.TenantId, cancellationToken)).Today)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "The date is after today in the tenant time zone.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["Through"] = ["La fecha no puede ser posterior a hoy."] });
        }

        var settings = await settingsRepository.FindAsync(command.TenantId, project.Id, cancellationToken);
        if (ProjectBillingIssuerFacts.CompanyIdOf(project.QuotationId, plan, settings) is null)
        {
            throw ProjectWriteRules.ChargeCompanyRequired();
        }

        var periodFrom = BillingCutSchedule.Of(plan.CutDay, settings).LastBefore(through).AddDays(1);
        var chargeId = await writer.CreateDraftAsync(
            command.TenantId, project, new ProjectDraftSpec(ProjectChargeKind.Executed, plan.Currency, through, periodFrom), cancellationToken);
        return await detailComposer.ComposeAsync(command.TenantId, project, chargeId, cancellationToken);
    }
}

/// <summary>El detalle de un cobro (tarjeta 650): permiso de cobros (403), proyecto 404 y cobro de ese proyecto 404
/// <c>projects.charge.not_found</c>.</summary>
public sealed class GetProjectChargeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeDetailComposer detailComposer)
    : IQueryHandler<GetProjectChargeQuery, ProjectChargeDetailDto>
{
    public async Task<ProjectChargeDetailDto> HandleAsync(GetProjectChargeQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        return await detailComposer.ComposeAsync(query.TenantId, project, query.ChargeId, cancellationToken);
    }
}

/// <summary>
/// El detalle de un cobro, un solo sitio para leerlo y para la respuesta de crearlo. Un borrador se calcula ahora
/// (<see cref="ProjectChargeDraftReader"/>); un cobro por horas ya confirmado (también facturado, pagado o anulado) responde lo que congeló
/// (tarjeta 651), sin mirar tarifas, roles ni empresa de hoy; uno de hito o de soporte, sus montos con las cuatro listas vacías. Los nombres
/// de las personas salen de una sola llamada.
/// </summary>
public sealed class ProjectChargeDetailComposer(
    IProjectChargeRepository charges,
    ProjectChargeComposer chargeComposer,
    ProjectChargeDraftReader draftReader,
    ProjectBillingPlanReader planReader,
    IProjectBillingSettingsRepository settingsRepository,
    IProjectsCompanyLookup companies,
    IProjectsMemberDirectory members,
    ITenantClock clock)
{
    public async Task<ProjectChargeDetailDto> ComposeAsync(
        Guid tenantId, Project project, Guid chargeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        var charge = await charges.FindAsync(tenantId, project.Id, chargeId, cancellationToken)
            ?? throw ProjectsNotFound.Charge(chargeId);
        // Una lectura para el borrador, la lista y «advance» (tarjeta 655).
        var all = await charges.ListByProjectAsync(tenantId, project.Id, cancellationToken);
        var view = charge.IsOpenDraft ? await draftReader.ReadAsync(tenantId, project, charge, all, cancellationToken) : null;
        var set = await chargeComposer.ComposeSetAsync(
            tenantId, project, all, view is null ? null : (charge.Id, view.Draft.Amounts), cancellationToken);
        var dto = set.Dtos.Single(candidate => candidate.Id == charge.Id);
        var company = view?.Company;
        var draft = view?.Draft;
        var epics = project.Epics.ToDictionary(epic => epic.Id, epic => epic.Name);
        if (draft is null && charge.Phases is { } phases)
        {
            // Lo congelado se arma con la forma de un borrador: un solo camino a la respuesta.
            draft = await FrozenAsync(tenantId, charge, phases, cancellationToken);
            company = new ProjectBillingCompanyDto(charge.BillingCompanyId!.Value, charge.BillingCompanyName!, charge.BillingChargesVat!.Value);
            epics = phases.Where(phase => phase.EpicId is not null).ToDictionary(phase => phase.EpicId!.Value, phase => phase.Name!);
        }

        // En un borrador, los fondos con que se calculó; en los demás, los de hoy sin este cobro, que descontó lo congelado.
        var funds = view?.Advance;
        // El borrador ya leyó el plan y los ajustes; los demás se leen aquí. Los dos deciden el corte que se muestra (tarjeta 725).
        var plan = view?.Plan ?? await planReader.ReadAsync(tenantId, project, cancellationToken);
        var settings = view is null ? await settingsRepository.FindAsync(tenantId, project.Id, cancellationToken) : view.Settings;
        if (view is null)
        {
            funds = ProjectChargeDraftReader.AdvanceFundsOf(plan, set.Charges, charge.Id);
        }

        var cut = ProjectBillingCutFacts.Of(plan, settings, (await clock.GetAsync(tenantId, cancellationToken)).Today);

        // «draft» es el calculado o el congelado; sin él (hito o soporte) el cobro no descontó nada.
        var advance = ProjectAdvanceDto.Of(
            funds, draft?.AdvanceSplit ?? ProjectAdvanceSplit.None, charge.Status == ProjectChargeStatus.Voided);

        if (draft is null)
        {
            company = (await ProjectBillingIssuerFacts.FindAsync(companies, tenantId, project, plan, settings, cancellationToken)).Company;
            return new ProjectChargeDetailDto(dto, charge.Currency, company, [], [], [], [], advance, cut.CutDay, cut.NextCutOn);
        }

        var names = await members.FindNamesAsync(
            tenantId,
            draft.Lines.Select(line => line.Hour.MemberId).Concat(draft.Unpriceable.Select(hour => hour.Hour.MemberId)).Distinct().ToList(),
            cancellationToken);
        string NameOf(Guid memberId) => names.GetValueOrDefault(memberId) ?? ProjectBoardComposer.NoName;

        return new ProjectChargeDetailDto(
            dto,
            charge.Currency,
            company,
            [.. InReadingOrder(draft.Lines, line => line.Hour, NameOf)
                .Select(line => new ProjectChargeLineDto(
                    line.Hour.EntryId,
                    line.Hour.StoryId,
                    ProjectStory.KeyOf(line.Hour.StoryNumber),
                    line.Hour.StoryTitle,
                    line.Hour.EpicId,
                    line.Hour.EpicId is { } epicId ? epics.GetValueOrDefault(epicId) : null,
                    line.Hour.MemberId,
                    NameOf(line.Hour.MemberId),
                    line.RoleId,
                    line.RoleName,
                    line.Hour.Date,
                    line.Hour.Minutes,
                    line.HourlyRate,
                    line.RateSource.ToString(),
                    line.ServiceType.Id,
                    line.ServiceType.Name,
                    line.TaxPercentage,
                    line.Value,
                    line.Included,
                    line.Late))],
            [.. InReadingOrder(draft.Unpriceable, hour => hour.Hour, NameOf)
                .Select(hour => new ProjectChargeUnpriceableDto(
                    hour.Hour.EntryId,
                    hour.Hour.StoryId,
                    ProjectStory.KeyOf(hour.Hour.StoryNumber),
                    hour.Hour.StoryTitle,
                    hour.Hour.MemberId,
                    NameOf(hour.Hour.MemberId),
                    hour.Hour.Date,
                    hour.Hour.Minutes,
                    hour.Reason.ToString(),
                    hour.Excluded))],
            [.. draft.Phases.Select(phase => new ProjectChargePhaseDto(
                phase.EpicId, phase.Name, phase.Estimated, phase.Billed, phase.ThisCharge, phase.Percent, phase.OverEstimate))],
            [.. draft.Taxes.Select(tax => new ProjectChargeTaxDto(tax.TaxPercentage, tax.Base, tax.TaxAmount))],
            advance,
            cut.CutDay,
            cut.NextCutOn);
    }

    private async Task<ProjectChargeDraft> FrozenAsync(
        Guid tenantId, ProjectCharge charge, IReadOnlyList<ChargeDraftPhase> phases, CancellationToken cancellationToken)
    {
        var lines = (await charges.ListLinesAsync(tenantId, charge.Id, cancellationToken)).Select(line => line.ToDraftLine()).ToList();
        return new ProjectChargeDraft(
            lines,
            [],
            phases,
            ChargeDraftCalculator.TaxesOf(lines, charge.AdvanceApplied),
            new ProjectChargeAmounts(charge.Base, charge.TaxableBase, charge.ExemptBase, charge.TaxAmount),
            charge.AdvanceApplied);
    }

    // El orden de las horas del detalle: fecha, historia por número, persona por nombre e id. Sólo aquí: el cálculo no ordena.
    private static IOrderedEnumerable<T> InReadingOrder<T>(
        IEnumerable<T> rows, Func<T, ClaimedHour> hourOf, Func<Guid, string> nameOf) =>
        rows.OrderBy(row => hourOf(row).Date)
            .ThenBy(row => hourOf(row).StoryNumber)
            .ThenBy(row => nameOf(hourOf(row).MemberId), StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => hourOf(row).EntryId);
}
