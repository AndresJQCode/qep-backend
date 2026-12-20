using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record AddProjectOptionalPhaseCommand(Guid TenantId, Guid ProjectId, Guid PhaseId, long ExpectedVersion) : ICommand<ProjectBoardDto>;

/// <summary>
/// Agrega al proyecto una fase opcional que el cliente no aceptó al aprobar (spec 2026-12-19, rebanada 5): su épica al final y una historia
/// por ítem en <c>ToDo</c>, dentro del alcance cotizado. Orden: permiso de gestionar, proyecto 404, versión 412, 422 <c>paused</c>, 409
/// <c>phase_already_added</c> y el agregado (422 <c>phase_not_optional</c>). El 409 vive aquí y no en el dominio porque
/// <see cref="ResourceConflictException"/> es de <c>BuildingBlocks.Application</c> y el dominio sólo lanza 422 (precedente:
/// <c>ProjectQuotationGate</c>); una fase obligatoria también está aceptada, pero no es opcional y sale 422. La fase sale de la foto del
/// alcance cotizado, no de la cotización: una aprobada no se edita, así que son lo mismo y no hace falta cruzar a Quotations. Quien agrega
/// sin membresía activa sigue pudiendo (la fila <c>Created</c> de cada historia sale sin actor, como al crear el proyecto), así que no usa
/// <c>RequireAsync</c>. Se audita por <see cref="IProjectsAuditPublisher"/>, no por <c>IAuditRecorder</c>: su entrada se acumula en el
/// <c>DbContext</c> del módulo y se perdería sin error. Devuelve el tablero entero: la pantalla que agrega es el tablero, y con él recibe
/// las épicas, las historias, <c>availableOptionalPhases</c> y la versión nueva sin un segundo viaje (BFF).
/// </summary>
public sealed class AddProjectOptionalPhaseHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectBoardComposer composer)
    : ICommandHandler<AddProjectOptionalPhaseCommand, ProjectBoardDto>
{
    private static readonly string[] ChangedFields = ["quotedScope", "epics", "stories"];

    public async Task<ProjectBoardDto> HandleAsync(AddProjectOptionalPhaseCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectBoardWriteGate.Ensure(project, command.ExpectedVersion);

        if (project.QuotedScope?.FindPhase(command.PhaseId) is { IsAddedOptional: true })
        {
            throw new ResourceConflictException(ProjectsErrorCodes.PhaseAlreadyAdded, "That optional phase is already in the project.");
        }

        var actorMemberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        project.AddOptionalPhase(command.PhaseId, actorMemberId, now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.OptionalPhaseAdded,
            ProjectsAuditActions.Resources.Project,
            project.Id.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}
