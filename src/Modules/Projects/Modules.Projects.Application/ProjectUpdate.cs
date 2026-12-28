using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>Las reglas del nombre y del responsable son las de las altas (<see cref="ProjectWriteRules"/>). Las claves del 422 son
/// <c>name</c> y <c>responsibleMemberId</c>.</summary>
public sealed class UpdateProjectValidator : AbstractValidator<UpdateProjectRequest>
{
    public UpdateProjectValidator()
    {
        RuleFor(request => request.Name).ProjectName();
        RuleFor(request => request.ResponsibleMemberId).ResponsibleMember();
    }
}

public sealed record UpdateProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, UpdateProjectRequest Request)
    : ICommand<ProjectBoardDto>;

/// <summary>
/// Cambia el nombre y el responsable de un proyecto (tarjeta 800). En este orden: permiso de gestionar (403), validador (422
/// <c>validation.failed</c>), proyecto (404), versión (412, aunque no haya cambios), que no esté terminado (409 <c>finished</c>) y, sólo si el responsable cambia, que pueda trabajar en
/// proyectos (422 <c>responsible_not_eligible</c>): así se puede renombrar un proyecto cuyo responsable se fue. No usa
/// <see cref="ProjectBoardWriteGate"/>: también se edita pausado. Sin cambios no audita ni guarda. No pide membresía activa, como crear y
/// pausar. Devuelve el tablero entero, que es la pantalla que edita (BFF).
/// </summary>
public sealed class UpdateProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsMemberDirectory members,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<UpdateProjectRequest> validator,
    ProjectBoardComposer composer)
    : ICommandHandler<UpdateProjectCommand, ProjectBoardDto>
{
    public async Task<ProjectBoardDto> HandleAsync(UpdateProjectCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectVersions.Ensure(project, command.ExpectedVersion);
        ProjectConflicts.EnsureNotFinished(project.Status);

        // El validador ya garantizó que ninguno de los dos es nulo.
        var responsibleId = command.Request.ResponsibleMemberId!.Value;
        if (responsibleId != project.ResponsibleMemberId
            && !await members.IsEligibleAsync(command.TenantId, responsibleId, cancellationToken))
        {
            throw ProjectWriteRules.ResponsibleNotEligible();
        }

        var now = clock.UtcNow;
        var changed = project.Update(command.Request.Name!, responsibleId, now);
        if (changed.Count > 0)
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.ProjectUpdated,
                ProjectsAuditActions.Resources.Project,
                project.Id.ToString(),
                "success",
                ProjectEditFields.ContractNames(changed),
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}

/// <summary>Los nombres con los que viajan a la auditoría los campos que cambiaron: los del cuerpo de la petición.</summary>
internal static class ProjectEditFields
{
    public static IReadOnlyCollection<string> ContractNames(IReadOnlyList<ProjectEditField> fields) =>
        fields.Select(field => field switch
        {
            ProjectEditField.Name => "name",
            ProjectEditField.ResponsibleMember => "responsibleMemberId",
            _ => throw new ArgumentOutOfRangeException(nameof(fields), field, "The field has no contract name."),
        }).ToList();
}
