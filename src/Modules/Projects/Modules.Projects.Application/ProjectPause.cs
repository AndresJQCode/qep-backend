using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record PauseProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion) : ICommand<ProjectBoardDto>;

public sealed record ResumeProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion) : ICommand<ProjectBoardDto>;

/// <summary>
/// Pausa un proyecto (spec 2026-12-20, rebanada 6): congela el tablero hasta reanudarlo. Orden: permiso de gestionar, proyecto 404, versión 412
/// y el agregado (422 <c>already_paused</c>). No usa <see cref="ProjectBoardWriteGate"/>: pausar no es una escritura del tablero. Quien pausa
/// sin membresía activa sigue pudiendo y la pausa queda sin autor (<c>PausedByMemberId</c> nulo); por eso no usa <c>RequireAsync</c>. Esperar
/// el anticipo (tarjeta 638) no pausa el proyecto: no hay pausa automática. Se audita por <see cref="IProjectsAuditPublisher"/>, no por <c>IAuditRecorder</c>: su
/// entrada se acumula en el <c>DbContext</c> del módulo y se perdería sin error. Sin validador: no hay cuerpo ni texto libre. Devuelve el
/// tablero entero: la pantalla que pausa es el tablero y repinta estado, <c>pausedAt</c>, <c>pausedByName</c>, <c>allowedActions</c> y la
/// versión nueva sin un segundo viaje (BFF).
/// </summary>
public sealed class PauseProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectBoardComposer composer)
    : ICommandHandler<PauseProjectCommand, ProjectBoardDto>
{
    public async Task<ProjectBoardDto> HandleAsync(PauseProjectCommand command, CancellationToken cancellationToken)
    {
        var project = await ProjectPauseFlow.LoadAsync(
            executionContext, tenantModules, projects, command.TenantId, command.ProjectId, command.ExpectedVersion, cancellationToken);

        var actorMemberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        project.Pause(actorMemberId, now);
        return await ProjectPauseFlow.PersistAsync(
            executionContext, auditPublisher, unitOfWork, composer, command.TenantId, project, ProjectsAuditActions.ProjectPaused, now, cancellationToken);
    }
}

/// <summary>
/// Reanuda un proyecto pausado (spec 2026-12-20, rebanada 6). Los mismos tres primeros pasos que <see cref="PauseProjectHandler"/> y el
/// agregado (422 <c>not_paused</c>). Exige <c>projects.manage</c> e <c>If-Match</c> como pausar. No pide membresía: reanudar no guarda
/// actor (queda en la auditoría por el sujeto) y borra <c>pausedAt</c> y <c>pausedByMemberId</c>. Devuelve el tablero entero por la misma
/// razón que pausar. No pasa por <see cref="ProjectBoardWriteGate"/>: reanudar es justamente escribir sobre un proyecto pausado.
/// </summary>
public sealed class ResumeProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ProjectBoardComposer composer)
    : ICommandHandler<ResumeProjectCommand, ProjectBoardDto>
{
    public async Task<ProjectBoardDto> HandleAsync(ResumeProjectCommand command, CancellationToken cancellationToken)
    {
        var project = await ProjectPauseFlow.LoadAsync(
            executionContext, tenantModules, projects, command.TenantId, command.ProjectId, command.ExpectedVersion, cancellationToken);

        var now = clock.UtcNow;
        project.Resume(now);
        return await ProjectPauseFlow.PersistAsync(
            executionContext, auditPublisher, unitOfWork, composer, command.TenantId, project, ProjectsAuditActions.ProjectResumed, now, cancellationToken);
    }
}

/// <summary>El cuerpo que comparten pausar y reanudar, en el orden de errores del spec: permiso (403), proyecto (404), versión (412) y, tras el
/// agregado, auditoría y guardado en el mismo <c>SaveChanges</c> y el tablero entero. Las dos acciones cambian los mismos tres campos.</summary>
internal static class ProjectPauseFlow
{
    private static readonly string[] ChangedFields = ["status", "pausedAt", "pausedByMemberId"];

    public static async Task<Project> LoadAsync(
        IExecutionContext executionContext,
        ITenantModules tenantModules,
        IProjectRepository projects,
        Guid tenantId,
        Guid projectId,
        long expectedVersion,
        CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, tenantId, ProjectsPermissions.Manage, cancellationToken);

        var project = await projects.FindAsync(tenantId, projectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(projectId);
        ProjectVersions.Ensure(project, expectedVersion);
        return project;
    }

    public static async Task<ProjectBoardDto> PersistAsync(
        IExecutionContext executionContext,
        IProjectsAuditPublisher auditPublisher,
        IProjectsUnitOfWork unitOfWork,
        ProjectBoardComposer composer,
        Guid tenantId,
        Project project,
        string auditAction,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            auditAction,
            ProjectsAuditActions.Resources.Project,
            project.Id.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(tenantId, project, cancellationToken);
    }
}
