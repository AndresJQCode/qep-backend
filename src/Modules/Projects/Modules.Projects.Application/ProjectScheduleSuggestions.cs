using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/schedule/suggest</c>. Sin <see cref="HoursPerDay"/> vale <see cref="SuggestProjectScheduleHandler.DefaultHoursPerDay"/>;
/// <see cref="StartsOn"/> es anulable para que lo ausente responda 422 con su campo y no 400.</summary>
public sealed record SuggestProjectScheduleRequest(DateOnly? StartsOn, int? HoursPerDay);

/// <summary>La forma del cuerpo: el 422 con campo. Una fecha de inicio pasada vale: el proyecto pudo empezar antes de cargar sus fechas.</summary>
public sealed class SuggestProjectScheduleValidator : AbstractValidator<SuggestProjectScheduleRequest>
{
    public SuggestProjectScheduleValidator()
    {
        RuleFor(request => request.StartsOn)
            .NotNull()
            .WithMessage("Elige la fecha de inicio.");
        RuleFor(request => request.HoursPerDay)
            .InclusiveBetween(1, 24)
            .WithMessage("Las horas por día van de 1 a 24.");
    }
}

/// <summary>Las fechas propuestas y las historias que quedaron con un día por no tener estimado. <c>changes</c> tiene la forma del cuerpo del
/// <c>PUT …/schedule</c> para que la pantalla la mande tal cual. <c>conflicts</c> (tarjeta 872) trae los choques que quedarían con historias que
/// ya tenían fechas, que la propuesta no mueve: la pantalla la aplica sin pasar por <c>preview</c> y sin esto no tendría cómo avisarlos. Viaja
/// siempre, vacío sin ninguno.</summary>
public sealed record ProjectScheduleSuggestionDto(
    IReadOnlyList<ProjectScheduleChangeDto> Changes,
    IReadOnlyList<Guid> WithoutEstimate,
    IReadOnlyList<ProjectScheduleConflictDto> Conflicts);

/// <summary>Las fechas propuestas de una historia: siempre las dos.</summary>
public sealed record ProjectScheduleChangeDto(Guid StoryId, DateOnly StartDate, DateOnly DueDate);

public sealed record SuggestProjectScheduleQuery(Guid TenantId, Guid ProjectId, SuggestProjectScheduleRequest Request)
    : IQuery<ProjectScheduleSuggestionDto>;

/// <summary>
/// Pide <c>projects.manage</c>. Orden: permiso (403), validador, proyecto 404 y la propuesta (<see cref="ProjectScheduleSuggestion"/>). No escribe: por
/// eso es una consulta, sin versión ni auditoría, y responde también con el proyecto pausado. El calendario se lee una vez, y sólo si hay historias
/// que proponer.
/// </summary>
public sealed class SuggestProjectScheduleHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IValidator<SuggestProjectScheduleRequest> validator,
    IProjectsWorkCalendar calendar)
    : IQueryHandler<SuggestProjectScheduleQuery, ProjectScheduleSuggestionDto>
{
    public const int DefaultHoursPerDay = 8;

    public async Task<ProjectScheduleSuggestionDto> HandleAsync(
        SuggestProjectScheduleQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        if (ProjectScheduleSuggestion.CandidatesOf(project).Count == 0)
        {
            return new ProjectScheduleSuggestionDto([], [], []);
        }

        // El validador ya garantizó la fecha.
        var startsOn = query.Request.StartsOn!.Value;
        var window = ProjectScheduleSuggestion.CalendarWindow(startsOn);
        var nonWorkingDays = await calendar.ListNonWorkingDaysAsync(
            query.TenantId, window.StartsOn, window.EndsOn, cancellationToken);
        var proposal = ProjectScheduleSuggestion.Propose(
            project, startsOn, query.Request.HoursPerDay ?? DefaultHoursPerDay, nonWorkingDays);

        return new ProjectScheduleSuggestionDto(
            proposal.Changes
                .Select(change => new ProjectScheduleChangeDto(change.StoryId, change.StartDate!.Value, change.DueDate!.Value))
                .ToList(),
            proposal.WithoutEstimate,
            proposal.Conflicts
                .Select(conflict => new ProjectScheduleConflictDto(conflict.StoryId, conflict.DependsOnStoryId))
                .ToList());
    }
}
