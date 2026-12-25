using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>PUT …/schedule</c>. Todo es anulable para que lo ausente responda 422 con su campo y no 400.</summary>
public sealed record SaveProjectScheduleRequest(IReadOnlyList<ProjectScheduleChangeRequest?>? Changes);

/// <summary>Las fechas que una historia debe quedar teniendo: el par completo, así que una fecha ausente es <c>null</c> y la borra. La pantalla
/// manda la fila entera, a diferencia del <c>PUT</c> de una historia, que conserva <c>startDate</c> cuando no viene.</summary>
public sealed record ProjectScheduleChangeRequest(Guid? StoryId, DateOnly? StartDate, DateOnly? DueDate);

/// <summary>La forma del cuerpo: el 422 con campo. Que cada historia sea del proyecto lo decide el agregado, que es quien las conoce.</summary>
public sealed class SaveProjectScheduleValidator : AbstractValidator<SaveProjectScheduleRequest>
{
    public SaveProjectScheduleValidator()
    {
        RuleFor(request => request.Changes)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .WithMessage("Envía al menos un cambio.")
            .Must(changes => changes!.Count <= ProjectSchedule.MaxChanges)
            .WithMessage($"Puedes guardar hasta {ProjectSchedule.MaxChanges} cambios a la vez.")
            .Must(HaveNoRepeatedStory)
            .WithMessage(ProjectSchedule.RepeatedStoryMessage);

        // Con más de MaxChanges sale un solo error y ninguna regla por fila corre.
        RuleForEach(request => request.Changes)
            .NotNull()
            .WithMessage("Indica la historia y sus fechas.")
            .ChildRules(row =>
            {
                row.RuleFor(item => item!.StoryId)
                    .NotNull()
                    .WithMessage("Indica la historia.")
                    .NotEqual(Guid.Empty)
                    .WithMessage("Indica la historia.");
                row.RuleFor(item => item!.StartDate)
                    .Must((item, startDate) => !ProjectStory.StartsAfterDue(startDate, item!.DueDate))
                    .WithMessage(ProjectStory.StartAfterDueMessage);
            })
            .When(request => request.Changes is null || request.Changes.Count <= ProjectSchedule.MaxChanges);
    }

    /// <summary>Las filas nulas y sin historia no cuentan: ya salen marcadas en su campo.</summary>
    private static bool HaveNoRepeatedStory(IReadOnlyList<ProjectScheduleChangeRequest?>? changes)
    {
        var ids = changes!.Select(change => change?.StoryId).OfType<Guid>().Where(id => id != Guid.Empty).ToList();
        return ids.Distinct().Count() == ids.Count;
    }
}

/// <summary>Responde el cronograma completo, con la <c>version</c> nueva: la pantalla repinta sin releer.</summary>
public sealed record SaveProjectScheduleCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, SaveProjectScheduleRequest Request)
    : ICommand<ProjectScheduleDto>;

/// <summary>
/// Pide <c>projects.manage</c>. Orden: permiso (403), validador, membresía (403), proyecto 404, versión 412, 422 <c>paused</c> y las reglas del
/// agregado. Audita una entrada por historia que cambió, como el <c>PUT</c> de una historia, y todo va en un solo guardado. Sin cambios no audita ni
/// guarda. Cambiar fechas no toca minutos ni estimado, así que no pasa por <see cref="ProjectHoursWriter"/>.
/// </summary>
public sealed class SaveProjectScheduleHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<SaveProjectScheduleRequest> validator,
    ProjectsCaller caller,
    ProjectScheduleComposer composer)
    : ICommandHandler<SaveProjectScheduleCommand, ProjectScheduleDto>
{
    public async Task<ProjectScheduleDto> HandleAsync(SaveProjectScheduleCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var actorMemberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectBoardWriteGate.Ensure(project, command.ExpectedVersion);

        // El validador ya garantizó la lista, sus filas y sus historias.
        var changes = command.Request.Changes!
            .Select(change => new StoryScheduleChange(change!.StoryId!.Value, change.StartDate, change.DueDate))
            .ToList();
        var now = clock.UtcNow;
        var edits = project.RescheduleStories(changes, actorMemberId, now);
        if (edits.Count > 0)
        {
            foreach (var edit in edits)
            {
                auditPublisher.Publish(
                    command.TenantId,
                    executionContext.SubjectId,
                    ProjectsAuditActions.StoryUpdated,
                    ProjectsAuditActions.Resources.Story,
                    edit.StoryId.ToString(),
                    "success",
                    ProjectStoryEditFields.ContractNames(edit.Fields),
                    now);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}
