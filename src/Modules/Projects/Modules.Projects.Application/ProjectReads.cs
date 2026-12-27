using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <param name="WaitingAdvance">El filtro «espera el anticipo» (tarjeta 638) tal como llega: <c>true</c> o <c>false</c> sin distinguir mayúsculas;
/// vacío o ausente es «sin filtro». Es un texto y no un <c>bool?</c> para que otro valor sea 422 <c>validation.failed</c> en
/// <c>waitingAdvance</c>, como <c>status</c>, y no el 400 del binding.</param>
/// <param name="HoursStatus">El filtro por consumo de horas (tarjeta 790), por nombre y sin distinguir mayúsculas; vacío o ausente es «sin
/// filtro». Otro valor es 422 en <c>hoursStatus</c>. Un proyecto sin estimado no sale con ningún valor.</param>
public sealed record ListProjectsQuery(Guid TenantId, string? Status, string? Search, string? WaitingAdvance, string? HoursStatus)
    : IQuery<ProjectListDto>;

/// <summary>El filtro <c>status</c> de la lista: los cuatro estados y <c>Finished</c>, que junta los dos terminados y sólo existe acá.</summary>
public enum ProjectStatusFilter
{
    Active,
    Paused,
    Closed,
    Cancelled,
    Finished,
}

/// <summary>El texto libre de la búsqueda lleva tope de largo: sin él, un <c>q</c> enorme llegaría hasta la consulta SQL. Mismo tope que <c>SearchPosProductsValidator</c>.</summary>
public sealed class ListProjectsValidator : AbstractValidator<ListProjectsQuery>
{
    public ListProjectsValidator() => RuleFor(query => query.Search).MaximumLength(200);
}

/// <summary>
/// La lista de proyectos (spec 2026-12-19) y, en la misma respuesta, las cotizaciones aprobadas que esperan su proyecto: sólo para quien
/// tiene <c>projects.manage</c>; sin él, <c>null</c>. Las cotizaciones aprobadas se piden por el puerto y se les quitan las que ya tienen
/// proyecto, en vez de paginar la lista de cotizaciones en un bucle.
/// </summary>
public sealed class ListProjectsHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectsMemberDirectory members,
    IProjectsQuotationSource quotations,
    ProjectAdvanceReader advances,
    ProjectBillingPlanReader planReader,
    ITenantClock clock,
    ITimeEntryRepository timeEntries,
    IValidator<ListProjectsQuery> validator,
    ILogger<ListProjectsHandler> logger)
    : IQueryHandler<ListProjectsQuery, ProjectListDto>
{
    public async Task<ProjectListDto> HandleAsync(ListProjectsQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        var statuses = StatusesOf(ParseByName<ProjectStatusFilter>(query.Status, "status"));
        var hoursFilter = ParseByName<HoursStatus>(query.HoursStatus, "hoursStatus");
        var waitingFilter = ParseWaitingAdvance(query.WaitingAdvance);

        var listed = await projects.ListAsync(query.TenantId, statuses, query.Search, cancellationToken);
        // Los planes se leen una sola vez para toda la lista (la lista no pagina) y sirven al anticipo y al plazo de soporte. Sólo los cotizados:
        // un proyecto en blanco no tiene plan acordado y pedirlo leería la moneda de la empresa sin necesidad. Uno ilegible no viene: el lector
        // lo registra y la fila sale sin anticipo pendiente y sin soporte.
        var plans = await planReader.ReadManyAsync(
            query.TenantId,
            listed.Where(row => row.QuotationId is not null)
                .Select(row => new ProjectBillingRef(row.Id, row.Name, row.QuotationId))
                .ToList(),
            cancellationToken);
        // El filtro del anticipo se aplica en memoria sobre el resultado del lote.
        var waiting = await advances.ListWaitingAsync(query.TenantId, listed, plans, cancellationToken);
        var today = (await clock.GetAsync(query.TenantId, cancellationToken)).Today;
        // Igual con las horas (tarjeta 790): una sola suma para toda la lista y el filtro en memoria.
        var logged = await timeEntries.SumInScopeMinutesByProjectAsync(
            query.TenantId, listed.Select(row => row.Id).ToList(), cancellationToken);
        var hours = listed.ToDictionary(
            row => row.Id,
            row => new HoursConsumption(logged.GetValueOrDefault(row.Id), ProjectEstimate.MinutesOf(row.Id, row.QuotedScope, logger)));
        var rows = listed
            .Where(row => waitingFilter is not { } wanted || waiting.Contains(row.Id) == wanted)
            .Where(row => hoursFilter is not { } wantedStatus || hours[row.Id].Status == wantedStatus)
            .ToList();
        var names = await members.FindNamesAsync(
            query.TenantId, rows.Select(row => row.ResponsibleMemberId).Distinct().ToList(), cancellationToken);
        var items = rows
            .Select(row => new ProjectListItemDto(
                row.Id,
                row.Name,
                row.CustomerName,
                row.QuotationId,
                row.QuotationNumber,
                names.GetValueOrDefault(row.ResponsibleMemberId) ?? ProjectBoardComposer.NoName,
                row.Status.ToString(),
                row.StoriesDone,
                row.StoriesTotal,
                row.EpicsTotal,
                waiting.Contains(row.Id),
                hours[row.Id].LoggedMinutes,
                hours[row.Id].EstimatedMinutes,
                hours[row.Id].Status?.ToString(),
                row.ClosedOn,
                row.ClosingNote,
                row.CancelledAt,
                row.CancelReason,
                plans.TryGetValue(row.Id, out var plan)
                    ? ProjectSupportTermDto.Of(SupportTerm.Of(plan.SupportDays, row.Status, row.ClosedOn), today)
                    : null))
            .ToList();

        return new ProjectListDto(items, ProjectsAuthorization.CanManage(executionContext)
            ? await QuotationsWithoutProjectAsync(query.TenantId, cancellationToken)
            : null);
    }

    private async Task<IReadOnlyList<QuotationWithoutProjectDto>> QuotationsWithoutProjectAsync(
        Guid tenantId, CancellationToken cancellationToken)
    {
        var approved = await quotations.ListApprovedAsync(tenantId, cancellationToken);
        var withProject = await projects.ListQuotationIdsWithProjectAsync(tenantId, cancellationToken);
        return approved
            .Where(quotation => !withProject.Contains(quotation.Id))
            .Select(quotation => new QuotationWithoutProjectDto(
                quotation.Id, quotation.Number, quotation.Name, quotation.CustomerName ?? ProjectBoardComposer.NoName))
            .ToList();
    }

    // Sin filtro, los vivos: los terminados se piden por su nombre o con Finished.
    private static IReadOnlyCollection<ProjectStatus> StatusesOf(ProjectStatusFilter? filter) => filter switch
    {
        null => Project.LiveStatuses,
        ProjectStatusFilter.Active => [ProjectStatus.Active],
        ProjectStatusFilter.Paused => [ProjectStatus.Paused],
        ProjectStatusFilter.Closed => [ProjectStatus.Closed],
        ProjectStatusFilter.Cancelled => [ProjectStatus.Cancelled],
        ProjectStatusFilter.Finished => Project.FinishedStatuses,
        _ => throw new ArgumentOutOfRangeException(nameof(filter), filter, "The filter has no statuses."),
    };

    // true o false sin distinguir mayúsculas; vacío es «sin filtro». Otro valor es un 422 con el campo en `errors`, como el estado (con bool? el
    // binder respondería 400). Calco de ParseVisibleInStore de Catalog.
    private static bool? ParseWaitingAdvance(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new ValidationException(
                [new ValidationFailure("waitingAdvance", "waitingAdvance tiene que ser true o false.")]);
    }

    // Por nombre y no con Enum.TryParse, que aceptaría «1». Otro valor es un 422 con el campo en `errors`; vacío es «sin filtro».
    private static TEnum? ParseByName<TEnum>(string? value, string field)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var name = Enum.GetNames<TEnum>()
            .FirstOrDefault(candidate => string.Equals(candidate, value.Trim(), StringComparison.OrdinalIgnoreCase));
        return name is not null
            ? Enum.Parse<TEnum>(name)
            : throw new ValidationException(
                [new ValidationFailure(field, $"Usa uno de: {string.Join(", ", Enum.GetNames<TEnum>())}.")]);
    }
}

public sealed record GetProjectQuery(Guid TenantId, Guid Id) : IQuery<ProjectBoardDto>;

/// <summary>El tablero de un proyecto (spec 2026-12-19). Un proyecto de otro tenant no se encuentra: 404 <c>projects.project.not_found</c>.</summary>
public sealed class GetProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectBoardComposer composer)
    : IQueryHandler<GetProjectQuery, ProjectBoardDto>
{
    public async Task<ProjectBoardDto> HandleAsync(GetProjectQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.Id, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.Id);
        return await composer.ComposeAsync(query.TenantId, project, cancellationToken);
    }
}

public sealed record GetProjectQuotedScopeQuery(Guid TenantId, Guid Id) : IQuery<QuotedScopeDto>;

/// <summary>
/// El alcance cotizado de un proyecto (spec 2026-12-19): la foto inmutable que se copió al crearlo, sin precios ni tarifas. Un proyecto
/// sin cotización no la tiene: 404 <c>projects.project.no_quoted_scope</c>. Los nombres del rol y del tipo de servicio salen de los
/// repositorios propios del módulo, archivados incluidos; un id que ya no existe viaja con el nombre en <c>null</c>.
/// </summary>
public sealed class GetProjectQuotedScopeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectRoleRepository roles,
    IServiceTypeRepository serviceTypes)
    : IQueryHandler<GetProjectQuotedScopeQuery, QuotedScopeDto>
{
    public async Task<QuotedScopeDto> HandleAsync(GetProjectQuotedScopeQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.Id, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.Id);
        if (project.QuotedScope is not { } scope || project.QuotationId is not { } quotationId)
        {
            throw ProjectsNotFound.NoQuotedScope(query.Id);
        }

        var roleNames = (await roles.ListAsync(query.TenantId, cancellationToken)).ToDictionary(role => role.Id, role => role.Name);
        var typeNames = (await serviceTypes.ListAsync(query.TenantId, cancellationToken)).ToDictionary(type => type.Id, type => type.Name);

        QuotedItemDto ItemOf(QuotedItem item) => new(
            item.Id,
            item.Text,
            item.Detail,
            item.ServiceTypeId,
            item.ServiceTypeId is { } typeId ? typeNames.GetValueOrDefault(typeId) : null,
            item.Estimates
                .Select(estimate => new QuotedEstimateDto(estimate.RoleId, roleNames.GetValueOrDefault(estimate.RoleId), estimate.Hours))
                .ToList());

        return new QuotedScopeDto(
            quotationId,
            project.QuotationNumber ?? string.Empty,
            scope.Phases
                .Select(phase => new QuotedPhaseDto(phase.Id, phase.Name, phase.Optional, phase.Accepted, phase.Items.Select(ItemOf).ToList()))
                .ToList(),
            scope.Items.Select(ItemOf).ToList(),
            scope.Assumptions,
            scope.Exclusions);
    }
}

public sealed record ListProjectMembersQuery(Guid TenantId) : IQuery<IReadOnlyList<ProjectMemberDto>>;

/// <summary>El selector de responsable (spec 2026-12-19): los miembros activos con <c>projects.work</c> o <c>projects.manage</c>.</summary>
public sealed class ListProjectMembersHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectsMemberDirectory members)
    : IQueryHandler<ListProjectMembersQuery, IReadOnlyList<ProjectMemberDto>>
{
    public async Task<IReadOnlyList<ProjectMemberDto>> HandleAsync(ListProjectMembersQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        return (await members.ListEligibleAsync(query.TenantId, cancellationToken))
            .Select(member => new ProjectMemberDto(member.MemberId, member.Name, member.Email))
            .ToList();
    }
}

/// <summary>
/// El tablero tal como la pantalla lo dibuja, compartido por crear y leer: una sola llamada a <c>FindNamesAsync</c> con el responsable y los
/// asignados; las épicas por <c>Position</c> y las historias por <c>Number</c>. Las horas y el cronómetro no cuestan una consulta por historia:
/// <c>LoggedMinutes</c> sale de una sola suma agrupada por proyecto (<see cref="ITimeEntryRepository.SumMinutesByStoryAsync"/>) y
/// <c>MyRunningTimer</c> de una membresía (que <see cref="ProjectsCaller"/> guarda por request) y, si la hay, una consulta del cronómetro, que
/// sólo se muestra si corre en una historia de este proyecto. <c>AllowedActions</c> sale de <see cref="ProjectBoardActions"/>, la misma fuente
/// que el detalle de una historia: cada rebanada agrega las suyas. Lo comparten también borrar una historia y crear o renombrar una épica,
/// que devuelven el tablero entero para que la pantalla repinte con la versión nueva y el contador de fuera del alcance recalculado, sin un
/// segundo viaje. La fecha objetivo, el estimado, los criterios y los avisos de atraso y exceso de cada historia salen de lo ya cargado y
/// de las reglas del dominio: la foto del alcance (<see cref="Project.EstimatedMinutesOf"/>) y un solo «hoy» de <see cref="ITenantClock"/>
/// por tablero.
/// </summary>
public sealed class ProjectBoardComposer(
    IExecutionContext executionContext,
    IProjectsMemberDirectory members,
    ITimeEntryRepository timeEntries,
    IStoryTimerRepository timers,
    ProjectsCaller caller,
    ProjectBillingPlanReader plans,
    ProjectAdvanceReader advances,
    IProjectChargeRepository charges,
    ITenantClock clock)
{
    /// <summary>El texto que la pantalla muestra cuando no hay nombre que mostrar (el responsable ya no es miembro, la cotización no trae
    /// cliente). Una sola, para que la lista, el tablero y la vista previa digan lo mismo.</summary>
    internal const string NoName = "Sin nombre";

    public async Task<ProjectBoardDto> ComposeAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        var memberIds = project.Stories
            .Where(story => story.AssigneeMemberId is not null)
            .Select(story => story.AssigneeMemberId!.Value)
            .Append(project.ResponsibleMemberId)
            .Concat(project.PausedByMemberId is { } pausedBy ? [pausedBy] : [])
            .Concat(project.Epics.Where(epic => epic.DeliveryRecordedByMemberId is not null).Select(epic => epic.DeliveryRecordedByMemberId!.Value))
            .Distinct()
            .ToList();
        var names = await members.FindNamesAsync(tenantId, memberIds, cancellationToken);
        var logged = await timeEntries.SumMinutesByStoryAsync(tenantId, project.Id, cancellationToken);
        MyRunningTimerDto? myTimer = null;
        if (await caller.FindAsync(tenantId, cancellationToken) is { } callerMemberId
            && await timers.FindRunningAsync(tenantId, callerMemberId, cancellationToken) is { } running
            && running.ProjectId == project.Id)
        {
            myTimer = new MyRunningTimerDto(running.StoryId, running.StartedAt);
        }

        var actions = ProjectBoardActions.ForBoard(executionContext, project.Status);
        var plan = await plans.ReadAsync(tenantId, project, cancellationToken);
        // En un proyecto terminado ya no se mueve ninguna historia: no espera nada y no se consulta (tarjeta 835).
        var pending = project.IsFinished ? null : await advances.FindPendingAsync(tenantId, project.Id, plan, cancellationToken);
        // «Hoy» en la zona de la empresa, una sola vez para todo el tablero.
        var today = (await clock.GetAsync(tenantId, cancellationToken)).Today;
        var hours = project.HoursOf(logged);
        var charged = await ChargedEpicsAsync(tenantId, project, plan, cancellationToken);
        var chargeable = await EventMilestonesAsync(tenantId, project, plan, cancellationToken);

        return new ProjectBoardDto(
            project.Id,
            project.Name,
            project.Status.ToString(),
            project.Version,
            project.CustomerId,
            project.CustomerName,
            project.QuotationId,
            project.QuotationNumber,
            project.ResponsibleMemberId,
            names.GetValueOrDefault(project.ResponsibleMemberId) ?? NoName,
            project.Epics
                .OrderBy(epic => epic.Position)
                .Select(epic => EpicOf(
                    project, epic, logged, names, charged.Contains(epic.Id), chargeable.ByEpic.GetValueOrDefault(epic.Id) ?? []))
                .ToList(),
            project.Stories
                .OrderBy(story => story.Number)
                .Select(story => StoryOf(
                    project,
                    story,
                    story.AssigneeMemberId is { } assignee ? names.GetValueOrDefault(assignee) : null,
                    logged.GetValueOrDefault(story.Id),
                    today))
                .ToList(),
            project.OutOfScopeCount,
            project.StoriesDone,
            project.Stories.Count,
            project.PausedAt,
            project.PausedByMemberId is { } pauser ? names.GetValueOrDefault(pauser) ?? NoName : null,
            myTimer,
            project.AvailableOptionalPhases
                .Select(phase => new AvailableOptionalPhaseDto(phase.Id, phase.Name, phase.Items.Count))
                .ToList(),
            actions.Allowed,
            actions.Paused,
            plan.BillingMode.ToString(),
            HoldOf(pending),
            hours.LoggedMinutes,
            hours.EstimatedMinutes,
            hours.Status?.ToString(),
            project.ClosedOn,
            project.ClosingNote,
            project.CancelledAt,
            project.CancelReason,
            chargeable.Closing,
            ProjectSupportTermDto.Of(SupportTerm.Of(plan.SupportDays, project.Status, project.ClosedOn), today));
    }

    // Los nombres de los hitos que un hecho dejaría cobrables ahora: cerrar, y entregar cada fase (por id de épica; sin entrada, ninguno).
    private sealed record EventMilestones(IReadOnlyList<string> Closing, IReadOnlyDictionary<Guid, IReadOnlyList<string>> ByEpic);

    // Con las mismas reglas con que se cobra: una consulta para el cierre y todas las entregas, y sólo cuando cambia la respuesta (quien puede
    // gestionar, un proyecto vivo y algún hito que mirar). Sólo nombres: el tablero no muestra dinero.
    private async Task<EventMilestones> EventMilestonesAsync(
        Guid tenantId, Project project, ProjectsBillingPlan plan, CancellationToken cancellationToken)
    {
        var none = new EventMilestones([], new Dictionary<Guid, IReadOnlyList<string>>());
        if (project.IsFinished || !executionContext.HasPermission(ProjectsPermissions.Manage))
        {
            return none;
        }

        var closing = ProjectPlanMilestones.OfClosing(plan);
        var deliveries = PhaseMilestonesOf(project, plan, epic => OffersRecordDelivery(project, epic));
        var ids = closing.Concat(deliveries.SelectMany(epic => epic.Milestones)).Select(milestone => milestone.Id).ToList();
        if (ids.Count == 0)
        {
            return none;
        }

        var latest = await charges.ListLatestOfMilestonesAsync(tenantId, project.Id, ids, cancellationToken);
        IReadOnlyList<string> ChargedNames(IReadOnlyList<ProjectsBillingMilestone> milestones) => milestones
            .Where(milestone => ProjectCharge.IsChargedOnEvent(latest.GetValueOrDefault(milestone.Id)))
            .Select(milestone => milestone.Name)
            .ToList();
        return new EventMilestones(
            ChargedNames(closing), deliveries.ToDictionary(epic => epic.Id, epic => ChargedNames(epic.Milestones)));
    }

    // Se le pregunta a la fuente de las acciones para no repetir cuándo se ofrece la entrega.
    private bool OffersRecordDelivery(Project project, ProjectEpic epic) => ProjectBoardActions
        .ForEpic(executionContext, project.Status, project.CanDeliverEpic(epic), canRevert: false)
        .Contains(nameof(ProjectBoardAction.RecordDelivery));

    private ProjectEpicDto EpicOf(
        Project project,
        ProjectEpic epic,
        IReadOnlyDictionary<Guid, int> logged,
        IReadOnlyDictionary<Guid, string> names,
        bool charged,
        IReadOnlyList<string> deliveryMilestones)
    {
        var hours = project.HoursOf(epic, logged);
        var delivery = epic.Delivery is { } delivered
            ? new ProjectEpicDeliveryDto(
                delivered.AcceptedOn,
                delivered.AcceptedByName,
                delivered.Note,
                delivered.RecordedByMemberId is { } recorder ? names.GetValueOrDefault(recorder) ?? NoName : null)
            : null;
        return new ProjectEpicDto(
            epic.Id, epic.Name, epic.Position, epic.SourcePhaseId, hours.LoggedMinutes, hours.EstimatedMinutes, hours.Status?.ToString(),
            delivery,
            ProjectBoardActions.ForEpic(
                executionContext, project.Status, project.CanDeliverEpic(epic), epic.IsDelivered && !charged),
            project.OpenStoriesOfDelivery(epic).Select(story => story.Id).ToList(),
            deliveryMilestones);
    }

    // Las épicas entregadas con un cobro vivo en alguno de sus hitos: una sola consulta para todo el tablero, y sólo cuando cambia la
    // respuesta (se puede revertir: projects.manage y proyecto activo, y hay una entrega con hito).
    private async Task<IReadOnlySet<Guid>> ChargedEpicsAsync(
        Guid tenantId, Project project, ProjectsBillingPlan plan, CancellationToken cancellationToken)
    {
        if (project.Status != ProjectStatus.Active || !executionContext.HasPermission(ProjectsPermissions.Manage))
        {
            return new HashSet<Guid>();
        }

        var milestonesByEpic = PhaseMilestonesOf(project, plan, epic => epic.IsDelivered);
        if (milestonesByEpic.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var live = await charges.ListLiveMilestonesAsync(
            tenantId,
            project.Id,
            milestonesByEpic.SelectMany(epic => epic.Milestones).Select(milestone => milestone.Id).ToList(),
            cancellationToken);
        return milestonesByEpic
            .Where(epic => epic.Milestones.Any(milestone => live.Contains(milestone.Id)))
            .Select(epic => epic.Id)
            .ToHashSet();
    }

    // Las épicas de una fase que cumplen la condición y tienen algún hito por entrega, con esos hitos.
    private static List<(Guid Id, IReadOnlyList<ProjectsBillingMilestone> Milestones)> PhaseMilestonesOf(
        Project project, ProjectsBillingPlan plan, Func<ProjectEpic, bool> predicate) => project.Epics
        .Where(epic => epic.SourcePhaseId is not null && predicate(epic))
        .Select(epic => (epic.Id, Milestones: ProjectPlanMilestones.OfPhase(plan, epic.SourcePhaseId!.Value)))
        .Where(epic => epic.Milestones.Count > 0)
        .ToList();

    private static ProjectStoryDto StoryOf(Project project, ProjectStory story, string? assigneeName, int loggedMinutes, DateOnly today)
    {
        var estimated = project.EstimatedMinutesOf(story);
        // Una sola lectura: la propiedad ordena y copia la lista cada vez.
        var criteria = story.Criteria;
        return new ProjectStoryDto(
            story.Id,
            story.Key,
            story.EpicId,
            story.Title,
            story.Column.ToString(),
            story.AssigneeMemberId,
            assigneeName,
            loggedMinutes,
            story.OutOfScope,
            story.DueDate,
            estimated,
            ProjectStory.IsOverEstimate(loggedMinutes, estimated),
            criteria.Count(criterion => criterion.Done),
            criteria.Count,
            story.IsOverdue(today));
    }

    // El dinero del anticipo sólo sale con projects.billing.manage (el tablero no muestra dinero a quien no cobra). El mismo permiso es el que
    // deja quitar la exigencia: si el aviso viene, el anticipo está pendiente, así que es lo único que falta saber (D-5).
    private ProjectAdvanceHoldDto? HoldOf(ProjectPendingAdvance? pending)
    {
        if (pending is null)
        {
            return null;
        }

        var canBill = executionContext.HasPermission(ProjectsPermissions.BillingManage);
        return new ProjectAdvanceHoldDto(canBill ? pending.Percent : null, canBill ? pending.Amount : null, canBill ? pending.Currency : null, canBill);
    }
}
