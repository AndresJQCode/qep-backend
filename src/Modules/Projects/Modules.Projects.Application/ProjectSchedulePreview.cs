using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>Lo que pasaría al guardar un cambio de fechas (tarjeta 786). <c>changes</c> trae primero las filas del cuerpo y después las que corre la
/// cadena, y se manda tal cual al <c>PUT …/schedule</c>. <c>conflicts</c> son los choques que quedan y tocan alguna de ellas. <c>endsOn</c> y
/// <c>previousEndsOn</c> cuentan los hitos por fecha, como el <c>endsOn</c> del <c>GET</c>: la pantalla compara los dos sin sumar nada.</summary>
public sealed record ProjectSchedulePreviewDto(
    IReadOnlyList<ProjectSchedulePreviewChangeDto> Changes,
    IReadOnlyList<ProjectScheduleConflictDto> Conflicts,
    DateOnly? EndsOn,
    DateOnly? PreviousEndsOn);

/// <summary><c>moved</c> es <c>true</c> en las que corre la cadena y <c>false</c> en las del cuerpo: la pantalla las marca distinto y desde el
/// backend se sabe cuál es cuál.</summary>
public sealed record ProjectSchedulePreviewChangeDto(Guid StoryId, DateOnly? StartDate, DateOnly? DueDate, bool Moved);

/// <summary>Una historia que seguiría empezando antes de que termine otra de la que depende.</summary>
public sealed record ProjectScheduleConflictDto(Guid StoryId, Guid DependsOnStoryId);

public sealed record PreviewProjectScheduleQuery(Guid TenantId, Guid ProjectId, SaveProjectScheduleRequest Request)
    : IQuery<ProjectSchedulePreviewDto>;

/// <summary>
/// Pide <c>projects.manage</c>. Orden: permiso (403), validador (el del <c>PUT …/schedule</c>: la misma forma y los mismos errores), proyecto 404 y
/// las filas contra el agregado. No escribe: sin unidad de trabajo, versión ni auditoría, y responde también con el proyecto pausado. El calendario
/// se lee una vez, y sólo si hay algo que correr.
/// </summary>
public sealed class PreviewProjectScheduleHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IValidator<SaveProjectScheduleRequest> validator,
    IProjectsWorkCalendar calendar,
    ProjectScheduleComposer composer)
    : IQueryHandler<PreviewProjectScheduleQuery, ProjectSchedulePreviewDto>
{
    public async Task<ProjectSchedulePreviewDto> HandleAsync(
        PreviewProjectScheduleQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);

        // El validador ya garantizó la lista, sus filas y sus historias.
        var changes = query.Request.Changes!
            .Select(change => new StoryScheduleChange(change!.StoryId!.Value, change.StartDate, change.DueDate))
            .ToList();
        project.EnsureScheduleChanges(changes);
        var window = ProjectScheduleShift.CalendarWindow(project, changes);
        var nonWorkingDays = window is null
            ? []
            : await calendar.ListNonWorkingDaysAsync(query.TenantId, window.StartsOn, window.EndsOn, cancellationToken);
        var shift = ProjectScheduleShift.Shift(project, changes, nonWorkingDays);

        var milestones = await composer.ListDateMilestonesAsync(query.TenantId, project, cancellationToken);
        var milestoneDates = milestones.Select(milestone => (DateOnly?)milestone.Date).ToList();
        var previous = ProjectSchedule.RangeOf(
            project.Stories.SelectMany(story => new[] { story.StartDate, story.DueDate }).Concat(milestoneDates));
        var next = ProjectSchedule.RangeOf(milestoneDates.Append(shift.StoriesEndOn));

        return new ProjectSchedulePreviewDto(
            shift.Changes
                .Select(change => new ProjectSchedulePreviewChangeDto(change.StoryId, change.StartDate, change.DueDate, change.Moved))
                .ToList(),
            shift.Conflicts
                .Select(conflict => new ProjectScheduleConflictDto(conflict.StoryId, conflict.DependsOnStoryId))
                .ToList(),
            next?.EndsOn,
            previous?.EndsOn);
    }
}
