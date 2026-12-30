using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetProjectScheduleQuery(Guid TenantId, Guid Id) : IQuery<ProjectScheduleDto>;

/// <summary>
/// El cronograma de un proyecto (spec 2026-12-25, tarjeta 782): las fechas de sus historias en el tiempo, en una sola respuesta, sin dinero.
/// <c>version</c> es la del proyecto. <c>today</c> viaja porque «hoy» es el de la zona de la empresa, no el del navegador. <c>startsOn</c> y
/// <c>endsOn</c> son la menor y la mayor fecha de las historias y los hitos por fecha, que la pantalla dibuja en el mismo eje; nulas sin ninguna
/// fecha. <c>storiesEndOn</c> es el último día de las historias, sin los hitos de pago, <c>null</c> si ninguna tiene fecha: viaja porque
/// <c>endsOn</c> incluye los hitos y no dice cuándo termina el trabajo. <c>nonWorkingDays</c> viaja calculado porque los
/// festivos los sabe el backend: cubre el rango con un margen a cada lado, recortado a pocos años de hoy. Las listas viajan siempre, vacías si no
/// hay nada. <c>allowedActions</c> evita que la pantalla replique la regla de permisos y de estado. <c>baseline</c> es la línea
/// base (tarjeta 788), <c>null</c> sin ella; <c>delayBusinessDays</c> compara el último día de las historias
/// de hoy contra <c>baseline.endsOn</c>, que es el fin de las historias al fijarla y no el <c>endsOn</c> de la raíz (un hito de pago posterior
/// taparía el atraso). Viaja calculado porque el conteo depende de los festivos, que sabe el backend: la pantalla no resta fechas.
/// </summary>
public sealed record ProjectScheduleDto(
    long Version,
    DateOnly Today,
    DateOnly? StartsOn,
    DateOnly? EndsOn,
    DateOnly? StoriesEndOn,
    IReadOnlyList<DateOnly> NonWorkingDays,
    IReadOnlyList<ProjectScheduleEpicDto> Epics,
    IReadOnlyList<ProjectScheduleStoryDto> Stories,
    IReadOnlyList<ProjectScheduleMilestoneDto> Milestones,
    ProjectScheduleBaselineDto? Baseline,
    int? DelayBusinessDays,
    IReadOnlyList<string> AllowedActions);

/// <summary>La línea base vigente: cuándo se fijó, quién (nunca <c>null</c>: «Sin nombre» si no lo hay) y el último día de las historias en ese
/// momento, que no cambia aunque después se borre la última.</summary>
public sealed record ProjectScheduleBaselineDto(DateTimeOffset SetAt, string SetByName, DateOnly EndsOn);

/// <summary>Una épica no guarda fechas: <c>startsOn</c> y <c>endsOn</c> salen de sus historias y viajan calculadas, como sus conteos, para que la
/// pantalla no agrupe ni sume.</summary>
public sealed record ProjectScheduleEpicDto(
    Guid Id, string Name, DateOnly? StartsOn, DateOnly? EndsOn, int StoriesDone, int StoriesTotal);

/// <summary>Las fechas salen tal como están guardadas: la que falta viaja <c>null</c>. <c>column</c> viaja por nombre. <c>assigneeName</c> es
/// <c>null</c> sin responsable o sin nombre, como en el tablero. <c>estimatedMinutes</c> y <c>overdue</c> son reglas del dominio (la foto del
/// alcance y el «hoy» de la empresa) que la pantalla no puede calcular. <c>dependsOnStoryIds</c> va por número de historia y vacía si no depende de
/// ninguna. <c>dependencyConflict</c> es <c>true</c> si empieza antes de que termine alguna de ellas: viaja porque la regla cuenta historias hechas y
/// fechas sueltas, y la pantalla no debe repetirla. <c>criteriaDone</c> y <c>criteriaTotal</c> son los criterios de aceptación cumplidos y
/// todos, los mismos conteos del tablero: el cronograma no trae los criterios, y van los dos y no un porcentaje para distinguir «sin criterios»
/// de «ninguno cumplido». <c>baselineStartDate</c> y <c>baselineDueDate</c> son las fechas de la línea base, <c>null</c>
/// si no estaba en ella. <c>delayBusinessDays</c> son los días hábiles entre la fecha objetivo acordada y la de hoy (positivo es atraso, negativo
/// adelanto), <c>null</c> si falta alguna o no se puede medir: viaja calculado porque los festivos los sabe el backend.</summary>
public sealed record ProjectScheduleStoryDto(
    Guid Id,
    string Key,
    string Title,
    Guid? EpicId,
    string Column,
    string? AssigneeName,
    DateOnly? StartDate,
    DateOnly? DueDate,
    int? EstimatedMinutes,
    int CriteriaDone,
    int CriteriaTotal,
    bool Overdue,
    IReadOnlyList<Guid> DependsOnStoryIds,
    bool DependencyConflict,
    DateOnly? BaselineStartDate,
    DateOnly? BaselineDueDate,
    int? DelayBusinessDays);

/// <summary>Un hito de pago por fecha: nombre y día, sin montos, porque esta lectura sólo pide <c>projects.read</c>.</summary>
public sealed record ProjectScheduleMilestoneDto(Guid Id, string Name, DateOnly Date);

/// <summary>
/// Arma el cronograma de un proyecto ya cargado: la respuesta del <c>GET</c> y la del <c>PUT</c> (tarjeta 784). Los nombres, el plan de cobro, el
/// «hoy» y, sólo si hay ventana, el calendario: una consulta por cosa, nunca una por historia, épica o día.
/// </summary>
public sealed class ProjectScheduleComposer(
    IExecutionContext executionContext,
    IProjectsMemberDirectory members,
    ProjectBillingPlanReader plans,
    ITenantClock clock,
    IProjectsWorkCalendar calendar)
{
    public async Task<ProjectScheduleDto> ComposeAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        var names = await members.FindNamesAsync(
            tenantId,
            project.Stories.Select(story => story.AssigneeMemberId).Append(project.BaselineSetByMemberId)
                .OfType<Guid>().Distinct().ToList(),
            cancellationToken);
        var milestones = await ListDateMilestonesAsync(tenantId, project, cancellationToken);
        var today = (await clock.GetAsync(tenantId, cancellationToken)).Today;
        var range = RangeOf(project, milestones);
        // La ventana cubre también la línea base: la pantalla sombrea sus barras y el atraso se mide con la misma lectura. Sin línea base, sus
        // fechas son nulas y la ventana es la del rango.
        var window = ProjectSchedule.NonWorkingWindow(
            ProjectSchedule.RangeOf(
                new[] { range?.StartsOn, range?.EndsOn, project.BaselineEndsOn }
                    .Concat(project.Stories.SelectMany(story => new[] { story.BaselineStartDate, story.BaselineDueDate }))),
            today);
        var nonWorkingDays = window is null
            ? []
            : await calendar.ListNonWorkingDaysAsync(tenantId, window.StartsOn, window.EndsOn, cancellationToken);
        var delay = new ScheduleDelay(window, nonWorkingDays.ToHashSet());
        var baseline = project.ScheduleBaseline;
        var dependsOn = project.DependsOnByStory();
        var conflicted = ProjectScheduleShift.ConflictsOf(project).Select(conflict => conflict.StoryId).ToHashSet();
        var storiesByEpic = project.Stories.Where(story => story.EpicId is not null).ToLookup(story => story.EpicId!.Value);
        var storiesEndOn = project.StoriesEndOn();

        return new ProjectScheduleDto(
            project.Version,
            today,
            range?.StartsOn,
            range?.EndsOn,
            storiesEndOn,
            nonWorkingDays,
            project.Epics.OrderBy(epic => epic.Position).Select(epic => EpicOf(epic, storiesByEpic[epic.Id].ToList())).ToList(),
            project.Stories
                .OrderBy(story => story.Number)
                .Select(story =>
                {
                    // La propiedad ordena y copia la lista en cada lectura: se lee una sola vez.
                    var criteria = story.Criteria;
                    return new ProjectScheduleStoryDto(
                        story.Id,
                        story.Key,
                        story.Title,
                        story.EpicId,
                        story.Column.ToString(),
                        story.AssigneeMemberId is { } assignee ? names.GetValueOrDefault(assignee) : null,
                        story.StartDate,
                        story.DueDate,
                        project.EstimatedMinutesOf(story),
                        criteria.Count(criterion => criterion.Done),
                        criteria.Count,
                        story.IsOverdue(today),
                        dependsOn[story.Id],
                        conflicted.Contains(story.Id),
                        story.BaselineStartDate,
                        story.BaselineDueDate,
                        story.BaselineDueDate is { } agreed && story.DueDate is { } due ? delay.Between(agreed, due) : null);
                })
                .ToList(),
            milestones,
            baseline is null
                ? null
                : new ProjectScheduleBaselineDto(
                    baseline.SetAt,
                    names.GetValueOrDefault(baseline.SetByMemberId) ?? ProjectBoardComposer.NoName,
                    baseline.EndsOn),
            baseline is not null && storiesEndOn is { } endsOn ? delay.Between(baseline.EndsOn, endsOn) : null,
            ProjectBoardActions.ForSchedule(executionContext, project.Status).Allowed);
    }

    /// <summary>Los hitos de pago por fecha del plan, por día. Los dibuja el cronograma y cuentan para su último día, también en la vista previa
    /// (tarjeta 786).</summary>
    public async Task<IReadOnlyList<ProjectScheduleMilestoneDto>> ListDateMilestonesAsync(
        Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        var plan = await plans.ReadAsync(tenantId, project, cancellationToken);

        // OrderBy es estable: dos hitos del mismo día quedan en el orden del plan.
        return plan.Milestones
            .Where(milestone => milestone.Trigger == ProjectMilestoneTrigger.Date && milestone.Date is not null)
            .Select(milestone => new ProjectScheduleMilestoneDto(milestone.Id, milestone.Name, milestone.Date!.Value))
            .OrderBy(milestone => milestone.Date)
            .ToList();
    }

    /// <summary>El rango del cronograma con las fechas guardadas: el <c>startsOn</c> y <c>endsOn</c> del <c>GET</c> y el
    /// <c>previousEndsOn</c> de la vista previa.</summary>
    internal static ProjectScheduleRange? RangeOf(Project project, IReadOnlyList<ProjectScheduleMilestoneDto> milestones) =>
        RangeOf(DatesOf(project.Stories), milestones);

    /// <summary>De la menor a la mayor entre las fechas de las historias y los hitos por fecha, que comparten eje.</summary>
    internal static ProjectScheduleRange? RangeOf(
        IEnumerable<DateOnly?> storyDates, IReadOnlyList<ProjectScheduleMilestoneDto> milestones) =>
        ProjectSchedule.RangeOf(storyDates.Concat(milestones.Select(milestone => (DateOnly?)milestone.Date)));

    private static IEnumerable<DateOnly?> DatesOf(IEnumerable<ProjectStory> stories) =>
        stories.SelectMany(story => new[] { story.StartDate, story.DueDate });

    private static ProjectScheduleEpicDto EpicOf(ProjectEpic epic, List<ProjectStory> stories)
    {
        var range = ProjectSchedule.RangeOf(DatesOf(stories));
        return new ProjectScheduleEpicDto(
            epic.Id,
            epic.Name,
            range?.StartsOn,
            range?.EndsOn,
            stories.Count(story => story.Column == StoryColumn.Done),
            stories.Count);
    }
}

/// <summary>Pide <c>projects.read</c>. Orden: permiso (403), el proyecto (404) y la respuesta (<see cref="ProjectScheduleComposer"/>).</summary>
public sealed class GetProjectScheduleHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectScheduleComposer composer)
    : IQueryHandler<GetProjectScheduleQuery, ProjectScheduleDto>
{
    public async Task<ProjectScheduleDto> HandleAsync(GetProjectScheduleQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.Id, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.Id);
        return await composer.ComposeAsync(query.TenantId, project, cancellationToken);
    }
}
