using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/close</c>: el día en que se cerró y una nota opcional.</summary>
public sealed record CloseProjectRequest(DateOnly? ClosedOn, string? Note);

/// <summary>El cuerpo de <c>POST …/cancel</c>.</summary>
public sealed record CancelProjectRequest(string? Reason);

/// <summary>Texto libre ⇒ validador, aunque el dominio valide: el tope se mide recortado. Que la fecha no sea posterior a hoy no va acá: «hoy»
/// depende de la zona de la empresa y lo da el dominio (<c>Project.Close</c>) con <c>validation.failed</c> en <c>ClosedOn</c>. Las claves del 422
/// quedan <c>closedOn</c> y <c>note</c>.</summary>
public sealed class CloseProjectValidator : AbstractValidator<CloseProjectRequest>
{
    public CloseProjectValidator()
    {
        RuleFor(request => request.ClosedOn)
            .NotNull().WithMessage("Elige la fecha de cierre.");
        RuleFor(request => request.Note).OptionalNote(Project.ClosingNoteMaxLength);
    }
}

/// <summary>El motivo es obligatorio. La clave del 422 queda <c>reason</c>.</summary>
public sealed class CancelProjectValidator : AbstractValidator<CancelProjectRequest>
{
    public CancelProjectValidator() => RuleFor(request => request.Reason).Reason(Project.CancelReasonMaxLength);
}

public sealed record CloseProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, CloseProjectRequest Request)
    : ICommand<ProjectBoardDto>;

/// <summary>
/// Cierra un proyecto (tarjeta 804) y, en la misma transacción, deja cobrables sus hitos de cierre y avisa al responsable si el plazo de soporte
/// ya está por vencer (tarjeta 806). Orden: permiso de gestionar (403), cuerpo
/// (422 <c>validation.failed</c>), proyecto 404, versión 412, 409 <c>invalid_transition</c> y, ya con la fila del proyecto bloqueada, el agregado
/// (422 <c>stories_open</c>, <c>timer_running</c> y la fecha posterior a hoy, el de la empresa). Los relojes se miran bajo ese candado: arrancar
/// uno no sube la versión. Quien cierra puede no tener membresía activa ni <c>projects.billing.manage</c>: el cobro no depende de ese permiso y
/// quien cobra se entera por el aviso. Devuelve el tablero.
/// </summary>
public sealed class CloseProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IStoryTimerRepository timers,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer,
    ProjectSupportNoticeWriter supportNotices,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectBoardComposer composer,
    IValidator<CloseProjectRequest> validator)
    : ICommandHandler<CloseProjectCommand, ProjectBoardDto>
{
    // Sólo nombres de campos, nunca sus valores.
    private static readonly string[] ChangedFields = ["status", "closedOn", "closingNote"];

    public async Task<ProjectBoardDto> HandleAsync(CloseProjectCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectVersions.Ensure(project, command.ExpectedVersion);
        ProjectConflicts.EnsureTransition(!project.IsFinished);

        var memberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var closedOn = command.Request.ClosedOn!.Value;
        // Un proyecto en blanco no tiene hitos ni soporte: no se lee el plan. Si el plan falta o no se puede leer, lanza y no se guarda nada.
        var plan = project.QuotationId is null
            ? null
            : await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        var targets = plan is null ? [] : ProjectPlanMilestones.TargetsOf(plan, ProjectPlanMilestones.OfClosing(plan));

        await writer.SaveClosingAsync(
            command.TenantId,
            project,
            targets,
            closedOn,
            memberId,
            calendar.UtcNow,
            async token =>
            {
                var running = await timers.ListByProjectAsync(command.TenantId, project.Id, token);
                var closing = project.Close(
                    closedOn, command.Request.Note, memberId, running.Count > 0, calendar.Today, calendar.UtcNow);
                auditPublisher.Publish(
                    command.TenantId,
                    executionContext.SubjectId,
                    ProjectsAuditActions.ProjectClosed,
                    ProjectsAuditActions.Resources.Project,
                    project.Id.ToString(),
                    "success",
                    ChangedFields,
                    calendar.UtcNow);
                await supportNotices.NotifyOnClosingAsync(
                    command.TenantId, project, closing.Id, plan?.SupportDays ?? 0, calendar.Today, calendar.UtcNow, token);
            },
            cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}

public sealed record CancelProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, CancelProjectRequest Request)
    : ICommand<ProjectBoardDto>;

/// <summary>
/// Cancela un proyecto (tarjeta 804): detiene los cronómetros que corran, de cualquier persona, y guarda su tiempo. No lee el plan ni toca
/// cobros. Orden: permiso de gestionar (403), cuerpo (422 <c>validation.failed</c>), proyecto 404, versión 412 y 409 <c>invalid_transition</c>.
/// Guarda por <see cref="ProjectHoursWriter"/> porque detener cambia las horas; los relojes se listan ya con la fila del proyecto bloqueada.
/// Devuelve el tablero.
/// </summary>
public sealed class CancelProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IStoryTimerRepository timers,
    ITimeEntryRepository timeEntries,
    IProjectsUnitOfWork unitOfWork,
    ProjectHoursWriter hours,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectBoardComposer composer,
    IValidator<CancelProjectRequest> validator)
    : ICommandHandler<CancelProjectCommand, ProjectBoardDto>
{
    // Sólo nombres de campos, nunca sus valores: el motivo queda en el historial de estados.
    private static readonly string[] ChangedFields = ["status", "cancelledAt", "cancelReason"];

    public async Task<ProjectBoardDto> HandleAsync(CancelProjectCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectVersions.Ensure(project, command.ExpectedVersion);
        ProjectConflicts.EnsureTransition(!project.IsFinished);

        var memberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        await hours.SaveAsync(
            command.TenantId,
            project.Id,
            async token =>
            {
                await unitOfWork.LockStatusAsync(command.TenantId, project.Id, token);
                foreach (var running in await timers.ListByProjectAsync(command.TenantId, project.Id, token))
                {
                    TimerStopping.Stop(executionContext, auditPublisher, timers, timeEntries, command.TenantId, running, calendar);
                }

                project.Cancel(command.Request.Reason!, memberId, calendar.UtcNow);
                auditPublisher.Publish(
                    command.TenantId,
                    executionContext.SubjectId,
                    ProjectsAuditActions.ProjectCancelled,
                    ProjectsAuditActions.Resources.Project,
                    project.Id.ToString(),
                    "success",
                    ChangedFields,
                    calendar.UtcNow);
            },
            calendar.UtcNow,
            cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}

public sealed record ReopenProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion) : ICommand<ProjectBoardDto>;

/// <summary>
/// Reabre un proyecto cerrado o cancelado (tarjeta 804): vuelve a <c>Active</c>. No anula cobros ni vuelve a arrancar relojes. Orden: permiso de
/// gestionar (403), proyecto 404, versión 412 y 409 <c>invalid_transition</c>. Sin cuerpo. Devuelve el tablero.
/// </summary>
public sealed class ReopenProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectBoardComposer composer)
    : ICommandHandler<ReopenProjectCommand, ProjectBoardDto>
{
    private static readonly string[] ChangedFields = ["status", "closedOn", "closingNote", "cancelledAt", "cancelReason"];

    public async Task<ProjectBoardDto> HandleAsync(ReopenProjectCommand command, CancellationToken cancellationToken)
    {
        var project = await ProjectStatusFlow.LoadAsync(
            executionContext, tenantModules, projects, command.TenantId, command.ProjectId, command.ExpectedVersion, cancellationToken);
        ProjectConflicts.EnsureTransition(project.IsFinished);

        var actorMemberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        project.Reopen(actorMemberId, now);
        return await ProjectStatusFlow.PersistAsync(
            executionContext, auditPublisher, unitOfWork, composer, command.TenantId, project, ProjectsAuditActions.ProjectReopened,
            ChangedFields, now, cancellationToken);
    }
}
