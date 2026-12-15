using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record ListProjectQuotationTasksQuery(Guid TenantId, Guid QuotationId) : IQuery<ProjectQuotationTasksDto>;

public sealed record CreateProjectQuotationTaskCommand(Guid TenantId, Guid QuotationId, CreateProjectTaskRequest Request)
    : ICommand<ProjectQuotationTaskDto>;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el 422 trae el campo. Las claves son la ruta CLR del cuerpo;
/// <c>ApiExceptionHandler</c> las baja a camelCase. Los topes del título y del detalle son los de Soporte
/// (<see cref="ProjectTaskLimits"/>), que es quien guarda la tarea.
/// </summary>
public sealed class CreateProjectTaskValidator : AbstractValidator<CreateProjectTaskRequest>
{
    public CreateProjectTaskValidator()
    {
        RuleFor(request => request.ClientRequestId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Falta la clave de la solicitud.");
        RuleFor(request => request.Title)
            .Cascade(CascadeMode.Stop)
            .Must(title => !string.IsNullOrWhiteSpace(title)).WithMessage("Escribe el título de la tarea.")
            .Must(title => title!.Trim().Length <= ProjectTaskLimits.TitleMaxLength)
            .WithMessage($"El título admite hasta {ProjectTaskLimits.TitleMaxLength} caracteres.");
        RuleFor(request => request.Detail)
            .Must(detail => detail is null || detail.Trim().Length <= ProjectTaskLimits.DetailMaxLength)
            .WithMessage($"El detalle admite hasta {ProjectTaskLimits.DetailMaxLength} caracteres.");
        RuleFor(request => request.AssigneeMemberId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige quién hace la tarea.");
        RuleFor(request => request.IsEstimation)
            .NotNull().WithMessage("Indica si es la tarea de estimación.");
    }
}

/// <summary>
/// Las tareas de una cotización de proyecto y a quién se le pueden dar (spec 2026-12-15 §2). Las tareas viven en Soporte: acá sólo
/// se leen por el puerto. Lo lee quien tiene <c>projects.read</c>; una cotización sin plan es 404; con el módulo de tareas apagado
/// es <c>422 quotation.project.tasks_unavailable</c> y no se le pregunta nada a Soporte.
/// </summary>
public sealed class ListProjectQuotationTasksHandler(
    IQuotationRepository repository,
    IProjectQuotationTasks tasks,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : IQueryHandler<ListProjectQuotationTasksQuery, ProjectQuotationTasksDto>
{
    public async Task<ProjectQuotationTasksDto> HandleAsync(
        ListProjectQuotationTasksQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);
        await ProjectQuotationTaskGuard.EnsureAvailableAsync(tenantModules, query.TenantId, cancellationToken);

        var listed = await tasks.ListAsync(query.TenantId, quotation.Id.Value, cancellationToken);
        var assignees = await tasks.ListAssigneesAsync(query.TenantId, cancellationToken);
        return new ProjectQuotationTasksDto(
            // Soporte ya las entrega por número ascendente: no se reordenan acá (un orden de texto mezclaría TAR-9 y TAR-10).
            [.. listed.Select(task => ProjectQuotationTaskMapping.ToDto(task, quotation))],
            [.. assignees
                .OrderBy(assignee => assignee.Name, StringComparer.InvariantCultureIgnoreCase)
                .Select(assignee => new ProjectTaskAssigneeDto(assignee.MemberId, assignee.Name))]);
    }
}

/// <summary>
/// Generar una tarea desde la cotización (spec 2026-12-15 §2, D-1 a D-6). Orden: gestor → validador → la cotización (404 si no es de
/// plan) → debe estar en borrador (<c>stage_invalid</c>) → módulo de tareas prendido → la fecha no es anterior a hoy en la zona del
/// tenant → el responsable está entre los que el puerto ofrece (<c>member_invalid</c>, CA-4) → alta por el puerto, que decide
/// con la clave si es nueva o es la misma (el reintento no duplica, CA-1). Una tarea común no cambia la cotización (D-4): sólo deja su
/// auditoría. Soporte nunca devuelve su código desde acá: lo que se puede prever se valida antes.
/// </summary>
public sealed class CreateProjectQuotationTaskHandler(
    IQuotationRepository repository,
    IProjectQuotationTasks tasks,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IValidator<CreateProjectTaskRequest> validator)
    : ICommandHandler<CreateProjectQuotationTaskCommand, ProjectQuotationTaskDto>
{
    public async Task<ProjectQuotationTaskDto> HandleAsync(
        CreateProjectQuotationTaskCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var request = command.Request;
        await validator.ValidateAndThrowAsync(request, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        quotation.EnsureAcceptsTasks();
        var isEstimation = request.IsEstimation!.Value;
        if (isEstimation && quotation.ProjectPlan!.EstimationTaskId is not null)
        {
            // D-3: reenviar el mismo POST de la tarea de estimación ya enlazada responde la misma tarea. Va antes de la guarda de D-5 (que es
            // para una clave distinta) y antes de la etapa: una cotización que ya pasó a precio igual devuelve su tarea en el reintento.
            await ProjectQuotationTaskGuard.EnsureAvailableAsync(tenantModules, command.TenantId, cancellationToken);
            if (await tasks.FindByClientRequestAsync(
                    command.TenantId, quotation.Id.Value, request.ClientRequestId!.Value, cancellationToken) is { } linked
                && linked.Id == quotation.ProjectPlan.EstimationTaskId)
            {
                return ProjectQuotationTaskMapping.ToDto(linked, quotation);
            }
        }

        if (isEstimation)
        {
            quotation.EnsureAcceptsEstimationTask();
        }

        await ProjectQuotationTaskGuard.EnsureAvailableAsync(tenantModules, command.TenantId, cancellationToken);
        if (isEstimation && quotation.ProjectPlan!.EstimationTaskId is not null)
        {
            // D-5: una sola, para una clave distinta. Se revisa antes de radicar para no dejar una tarea huérfana en Soporte.
            throw new ValidationException(
                [new ValidationFailure(
                    nameof(CreateProjectTaskRequest.IsEstimation), "Esta cotización ya tiene una tarea de estimación.")]);
        }

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        if (request.DueOn is { } dueOn && dueOn < calendar.Today)
        {
            throw new ValidationException(
                [new ValidationFailure(nameof(CreateProjectTaskRequest.DueOn), "La fecha de la tarea no puede ser anterior a hoy.")]);
        }

        var assigneeId = request.AssigneeMemberId!.Value;
        var offered = await tasks.ListAssigneesAsync(command.TenantId, cancellationToken);
        if (!offered.Any(assignee => assignee.MemberId == assigneeId))
        {
            throw new QuotationsDomainException(
                ProjectErrors.MemberInvalid,
                "El responsable tiene que ser un miembro activo que reciba tareas y pueda ver Proyectos.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["AssigneeMemberId"] = ["Elige a alguien que pueda recibir tareas y ver Proyectos."],
                });
        }

        var actor = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var title = request.Title!.Trim();
        var detail = request.Detail?.Trim();
        var creation = await tasks.CreateAsync(
            new ProjectTaskDraft(
                command.TenantId,
                quotation.Id.Value,
                $"{quotation.QuotationNumber} · {quotation.ProjectPlan!.Name}",
                request.ClientRequestId!.Value,
                title,
                string.IsNullOrEmpty(detail) ? title : detail,
                assigneeId,
                request.DueOn,
                actor.Value,
                isEstimation),
            cancellationToken);
        if (creation.Outcome == ProjectTaskCreationOutcome.KeyTaken || creation.Task is null)
        {
            throw new ValidationException(
                [new ValidationFailure(nameof(CreateProjectTaskRequest.ClientRequestId), "Esa solicitud ya se usó en otra cotización.")]);
        }

        if (isEstimation && quotation.ProjectPlan!.EstimationTaskId != creation.Task.Id)
        {
            // Creada o encontrada por la clave (la vez anterior la tarea quedó sin enlazar, D-2): su responsable pasa a ser el
            // estimador y la cotización sube de versión. Es lo único que una tarea le cambia a la cotización (D-4).
            var estimator = assigneeId;
            if (creation.Outcome == ProjectTaskCreationOutcome.Repeated)
            {
                // Una tarea que ya existe no es la que describe el cuerpo: se enlaza sólo si se pidió de estimación con esa clave y sigue
                // viva, y su estimador es su responsable de ahora (que puede ser otro que el del cuerpo) y no el del cuerpo.
                if (!creation.Task.RequestedAsEstimation)
                {
                    throw new ValidationException(
                        [new ValidationFailure(
                            nameof(CreateProjectTaskRequest.IsEstimation), "Esa solicitud ya se usó para una tarea que no es de estimación.")]);
                }

                if (creation.Task.State == ProjectTaskState.Done)
                {
                    throw new ValidationException(
                        [new ValidationFailure(
                            nameof(CreateProjectTaskRequest.IsEstimation), "La tarea de estimación de esa solicitud ya terminó.")]);
                }

                estimator = creation.Task.AssigneeMemberId ?? assigneeId;
                if (estimator != assigneeId && !offered.Any(assignee => assignee.MemberId == estimator))
                {
                    throw new QuotationsDomainException(
                        ProjectErrors.MemberInvalid,
                        "El responsable tiene que ser un miembro activo que reciba tareas y pueda ver Proyectos.",
                        new Dictionary<string, string[]>(StringComparer.Ordinal)
                        {
                            ["AssigneeMemberId"] = ["Elige a alguien que pueda recibir tareas y ver Proyectos."],
                        });
                }
            }

            var now = calendar.UtcNow;
            quotation.AssignEstimationTask(creation.Task.Id, new MemberId(estimator), actor, now);
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                "quotation.project.estimation_task_assigned",
                quotation.Id.ToString(),
                "success",
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        else if (creation.Outcome == ProjectTaskCreationOutcome.Created)
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                "quotation.project.task_created",
                quotation.Id.ToString(),
                "success",
                calendar.UtcNow);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ProjectQuotationTaskMapping.ToDto(creation.Task, quotation);
    }
}

/// <summary>La tarea como la pinta la lista: el estado por nombre y <c>IsEstimation</c> calculado contra el plan.</summary>
internal static class ProjectQuotationTaskMapping
{
    public static ProjectQuotationTaskDto ToDto(ProjectTaskView task, Quotation quotation) =>
        new(
            task.Id,
            task.Number,
            task.Title,
            task.AssigneeMemberId,
            task.AssigneeName,
            task.DueOn,
            task.State.ToString(),
            task.DoneAt,
            quotation.ProjectPlan?.EstimationTaskId == task.Id);
}

/// <summary>Las rutas de tareas necesitan el módulo <c>support</c>: sin él, <c>422 quotation.project.tasks_unavailable</c>.</summary>
internal static class ProjectQuotationTaskGuard
{
    public static async Task EnsureAvailableAsync(
        ITenantModules tenantModules, Guid tenantId, CancellationToken cancellationToken)
    {
        if (!await ProjectTaskAvailability.IsAvailableAsync(tenantModules, tenantId, cancellationToken))
        {
            throw new QuotationsDomainException(
                ProjectErrors.TasksUnavailable,
                "Las tareas no están disponibles: el espacio de trabajo no tiene prendido el módulo de tareas.");
        }
    }
}
