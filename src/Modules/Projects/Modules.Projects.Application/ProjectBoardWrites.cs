using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record DeleteProjectStoryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion) : ICommand<ProjectBoardDto>;

/// <summary>
/// Borra una historia (spec 2026-12-19, rebanada 3, P14): sólo una agregada fuera del alcance cotizado y sin registros de tiempo; en un
/// proyecto en blanco, cualquiera sin tiempo. Orden: permiso de gestionar, proyecto 404, historia 404, versión 412, puerto de tiempo y el
/// agregado (422 <c>from_quoted_scope</c> y <c>has_time</c>). Borrar no deja actividad de la historia —se va con ella— y por eso no pide
/// membresía. Devuelve el tablero entero: la pantalla que borra es el tablero y necesita su versión nueva, el contador de fuera del
/// alcance recalculado y las épicas sin un segundo viaje (BFF).
/// </summary>
public sealed class DeleteProjectStoryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectStoryTimeProbe timeProbe,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ProjectBoardComposer composer)
    : ICommandHandler<DeleteProjectStoryCommand, ProjectBoardDto>
{
    private static readonly string[] ChangedFields = ["story"];

    public async Task<ProjectBoardDto> HandleAsync(DeleteProjectStoryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var story = project.Stories.FirstOrDefault(candidate => candidate.Id == command.StoryId)
            ?? throw ProjectsNotFound.Story(command.StoryId);
        ProjectVersions.Ensure(project, command.ExpectedVersion);

        var hasTime = await timeProbe.HasTimeAsync(command.TenantId, story.Id, cancellationToken);
        var now = clock.UtcNow;
        project.RemoveStory(story.Id, hasTime, now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.StoryDeleted,
            ProjectsAuditActions.Resources.Story,
            story.Id.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}

public sealed record CreateProjectEpicCommand(
    Guid TenantId, Guid ProjectId, long ExpectedVersion, ProjectEpicWriteRequest Request) : ICommand<ProjectBoardDto>;

/// <summary>
/// Crea una épica al final del tablero (spec 2026-12-19, rebanada 3). Orden: permiso de gestionar, validador, proyecto 404, versión 412 y el
/// agregado. Devuelve el tablero entero: la pantalla que gestiona épicas es el tablero, y necesita la versión nueva (la SPA la lee del
/// cuerpo, no del <c>ETag</c>) y las épicas en orden, que es lo que repinta, sin un segundo viaje (BFF).
/// </summary>
public sealed class CreateProjectEpicHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ProjectEpicWriteRequest> validator,
    ProjectBoardComposer composer)
    : ICommandHandler<CreateProjectEpicCommand, ProjectBoardDto>
{
    private static readonly string[] ChangedFields = ["name"];

    public async Task<ProjectBoardDto> HandleAsync(CreateProjectEpicCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectVersions.Ensure(project, command.ExpectedVersion);

        var now = clock.UtcNow;
        // El validador ya garantizó que el nombre no es nulo.
        var epic = project.AddEpic(command.Request.Name!, now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.EpicCreated,
            ProjectsAuditActions.Resources.Epic,
            epic.Id.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}

public sealed record RenameProjectEpicCommand(
    Guid TenantId, Guid ProjectId, Guid EpicId, long ExpectedVersion, ProjectEpicWriteRequest Request) : ICommand<ProjectBoardDto>;

/// <summary>
/// Renombra una épica (spec 2026-12-19, rebanada 3). Orden: permiso de gestionar, validador, proyecto 404, épica 404
/// <c>projects.epic.not_found</c>, versión 412 y el agregado. Guardar el mismo nombre (recortado) no sube la versión, ni audita, ni guarda.
/// Devuelve el tablero entero por la misma razón que crear una épica.
/// </summary>
public sealed class RenameProjectEpicHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ProjectEpicWriteRequest> validator,
    ProjectBoardComposer composer)
    : ICommandHandler<RenameProjectEpicCommand, ProjectBoardDto>
{
    private static readonly string[] ChangedFields = ["name"];

    public async Task<ProjectBoardDto> HandleAsync(RenameProjectEpicCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var epic = project.Epics.FirstOrDefault(candidate => candidate.Id == command.EpicId)
            ?? throw ProjectsNotFound.Epic(command.EpicId);
        ProjectVersions.Ensure(project, command.ExpectedVersion);

        var now = clock.UtcNow;
        if (project.RenameEpic(epic.Id, command.Request.Name!, now))
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.EpicRenamed,
                ProjectsAuditActions.Resources.Epic,
                epic.Id.ToString(),
                "success",
                ChangedFields,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}

public sealed record CreateProjectStoryCommand(
    Guid TenantId, Guid ProjectId, long ExpectedVersion, CreateProjectStoryRequest Request) : ICommand<ProjectStoryResult>;

/// <summary>
/// Agrega una historia al tablero (spec 2026-12-19, rebanada 3). El orden es el del contrato: permiso de gestionar, validador, membresía
/// de quien llama (la creación deja una fila <c>Created</c> con su actor), proyecto 404, versión 412, tipo de servicio (sólo en un
/// proyecto con cotización y con id; archivado cuenta como no encontrado) y el agregado, que valida la épica y el tipo requerido y
/// numera la historia. La auditoría se publica por <see cref="IProjectsAuditPublisher"/> y la actividad la guarda la unidad de trabajo,
/// las dos en el mismo <c>SaveChanges</c>.
/// </summary>
public sealed class CreateProjectStoryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IServiceTypeRepository serviceTypes,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<CreateProjectStoryRequest> validator,
    ProjectsCaller caller,
    ProjectStoryDetailComposer composer)
    : ICommandHandler<CreateProjectStoryCommand, ProjectStoryResult>
{
    public async Task<ProjectStoryResult> HandleAsync(CreateProjectStoryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var actorMemberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectVersions.Ensure(project, command.ExpectedVersion);

        var request = command.Request;
        // En un proyecto en blanco el tipo se ignora y no se busca: sólo cuenta cuando la historia nace fuera del alcance cotizado.
        if (project.QuotationId is not null && request.ServiceTypeId is { } serviceTypeId)
        {
            var type = await serviceTypes.FindAsync(command.TenantId, serviceTypeId, cancellationToken);
            if (type is null || type.IsArchived)
            {
                throw new ProjectsDomainException(
                    ProjectsErrorCodes.StoryServiceTypeNotFound,
                    "The service type does not exist or is archived.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["ServiceTypeId"] = ["Ese tipo de servicio ya no está disponible; elige otro."],
                    });
            }
        }

        var now = clock.UtcNow;
        // El validador ya garantizó que el título no es nulo.
        var story = project.AddStory(request.Title!, request.EpicId, request.ServiceTypeId, actorMemberId, now);
        var changed = new List<string> { "title" };
        if (request.EpicId is not null)
        {
            changed.Add("epicId");
        }

        // Lo que se guardó, no lo que se envió: en un proyecto en blanco el dominio descarta el tipo.
        if (story.ServiceTypeId is not null)
        {
            changed.Add("serviceTypeId");
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.StoryCreated,
            ProjectsAuditActions.Resources.Story,
            story.Id.ToString(),
            "success",
            changed,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var activity = await projects.ListActivityAsync(command.TenantId, story.Id, cancellationToken);
        return await composer.ComposeAsync(command.TenantId, project, story, activity, cancellationToken);
    }
}

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. El título usa la misma
/// regla que la edición de una historia (<see cref="ProjectStoryRules"/>); <c>EpicId</c> y <c>ServiceTypeId</c>, si vienen, no son
/// <see cref="Guid.Empty"/>. El 422 lleva las claves en camelCase por <c>ApiExceptionHandler</c>.
/// </summary>
public sealed class CreateProjectStoryValidator : AbstractValidator<CreateProjectStoryRequest>
{
    public CreateProjectStoryValidator()
    {
        RuleFor(request => request.Title).StoryTitle();
        RuleFor(request => request.EpicId)
            .NotEqual(Guid.Empty)
            .When(request => request.EpicId is not null);
        RuleFor(request => request.ServiceTypeId)
            .NotEqual(Guid.Empty)
            .When(request => request.ServiceTypeId is not null);
    }
}

/// <summary>El nombre de una épica: obligatorio y de hasta <see cref="ProjectEpic.NameMaxLength"/> caracteres recortado. Clave <c>name</c>.</summary>
public sealed class ProjectEpicWriteValidator : AbstractValidator<ProjectEpicWriteRequest>
{
    public ProjectEpicWriteValidator() =>
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el nombre de la épica.")
            .Must(name => name!.Trim().Length <= ProjectEpic.NameMaxLength)
            .WithMessage($"El nombre de la épica admite hasta {ProjectEpic.NameMaxLength} caracteres.");
}
