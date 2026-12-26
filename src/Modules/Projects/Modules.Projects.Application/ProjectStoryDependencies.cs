using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>PUT …/stories/{storyId}/dependencies</c>: la lista completa, que reemplaza la anterior. Es anulable para que lo
/// ausente responda 422 con su campo y no 400, ni se tome por vacía y las borre todas.</summary>
public sealed record SetStoryDependenciesRequest(IReadOnlyList<Guid?>? DependsOnStoryIds);

/// <summary>La forma del cuerpo: el 422 con campo. Que cada historia sea del proyecto y no cierre un ciclo lo decide el agregado.</summary>
public sealed class SetStoryDependenciesValidator : AbstractValidator<SetStoryDependenciesRequest>
{
    public SetStoryDependenciesValidator()
    {
        RuleFor(request => request.DependsOnStoryIds)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .WithMessage("Envía la lista de dependencias, aunque esté vacía.")
            .Must(ids => ids!.Count <= ProjectStory.MaxDependencies)
            .WithMessage($"Una historia puede depender de hasta {ProjectStory.MaxDependencies} historias.")
            .Must(HaveNoRepeatedStory)
            .WithMessage(ProjectStory.RepeatedDependencyMessage);

        // Con más del tope sale un solo error y ninguna regla por elemento corre.
        RuleForEach(request => request.DependsOnStoryIds)
            .NotNull()
            .WithMessage("Indica la historia.")
            .NotEqual(Guid.Empty)
            .WithMessage("Indica la historia.")
            .When(request => request.DependsOnStoryIds is null || request.DependsOnStoryIds.Count <= ProjectStory.MaxDependencies);
    }

    /// <summary>Los elementos nulos y vacíos no cuentan: ya salen marcados en su campo.</summary>
    private static bool HaveNoRepeatedStory(IReadOnlyList<Guid?>? dependsOnStoryIds)
    {
        var ids = dependsOnStoryIds!.OfType<Guid>().Where(id => id != Guid.Empty).ToList();
        return ids.Distinct().Count() == ids.Count;
    }
}

/// <summary>Responde el cronograma completo, con la <c>version</c> nueva: la pantalla repinta sin releer.</summary>
public sealed record SetStoryDependenciesCommand(
    Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion, SetStoryDependenciesRequest Request)
    : ICommand<ProjectScheduleDto>;

/// <summary>
/// Pide <c>projects.manage</c>. Orden: permiso (403), validador, membresía (403), proyecto 404, historia 404, versión 412, 422 <c>paused</c> y las
/// reglas del agregado. Si el conjunto cambió audita la historia y guarda; si no, ninguna de las dos. No toca fechas ni minutos, así que no
/// pasa por <see cref="ProjectHoursWriter"/>.
/// </summary>
public sealed class SetStoryDependenciesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<SetStoryDependenciesRequest> validator,
    ProjectsCaller caller,
    ProjectScheduleComposer composer)
    : ICommandHandler<SetStoryDependenciesCommand, ProjectScheduleDto>
{
    private static readonly string[] ChangedFields = ["dependsOnStoryIds"];

    public async Task<ProjectScheduleDto> HandleAsync(SetStoryDependenciesCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var actorMemberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var (project, story) = await ProjectStoryLoader.LoadForWriteAsync(
            projects, command.TenantId, command.ProjectId, command.StoryId, command.ExpectedVersion, cancellationToken);

        // El validador ya garantizó la lista y sus historias.
        var dependsOnStoryIds = command.Request.DependsOnStoryIds!.Select(id => id!.Value).ToList();
        var now = clock.UtcNow;
        if (project.SetStoryDependencies(story.Id, dependsOnStoryIds, actorMemberId, now))
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.StoryUpdated,
                ProjectsAuditActions.Resources.Story,
                story.Id.ToString(),
                "success",
                ChangedFields,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}
