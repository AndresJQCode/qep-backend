using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>Fija la línea base con las fechas de hoy y reemplaza la anterior (spec 2026-12-25, tarjeta 788). Sin cuerpo: responde el cronograma
/// completo, con la <c>version</c> nueva, para que la pantalla repinte sin releer.</summary>
public sealed record SetScheduleBaselineCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion) : ICommand<ProjectScheduleDto>;

/// <summary>
/// Pide <c>projects.manage</c>. Orden: permiso (403), membresía (403), proyecto 404, versión 412, 422 <c>paused</c> y el agregado (422
/// <c>nothing_scheduled</c>). Cada reemplazo deja su entrada de auditoría, también con las mismas fechas: ahí queda quién y cuándo. Sin
/// validador: no hay cuerpo.
/// </summary>
public sealed class SetScheduleBaselineHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectScheduleComposer composer)
    : ICommandHandler<SetScheduleBaselineCommand, ProjectScheduleDto>
{
    private static readonly string[] ChangedFields = ["baseline"];

    public async Task<ProjectScheduleDto> HandleAsync(SetScheduleBaselineCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        var actorMemberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectBoardWriteGate.Ensure(project, command.ExpectedVersion);

        var now = clock.UtcNow;
        project.SetScheduleBaseline(actorMemberId, now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ProjectBaselineSet,
            ProjectsAuditActions.Resources.Project,
            project.Id.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}
