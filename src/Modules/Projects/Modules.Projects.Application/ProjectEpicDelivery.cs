using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/epics/{epicId}/delivery</c>: el día en que el cliente aceptó, quién y una nota opcional.</summary>
public sealed record RecordEpicDeliveryRequest(DateOnly? AcceptedOn, string? AcceptedByName, string? Note);

/// <summary>Texto libre ⇒ validador, aunque el dominio valide: los topes se miden recortados. Que la fecha no sea posterior a hoy no va acá:
/// «hoy» depende de la zona de la empresa y lo da el dominio (<c>Project.DeliverEpic</c>) con <c>validation.failed</c> en <c>AcceptedOn</c>.
/// Las claves del 422 quedan <c>acceptedOn</c>, <c>acceptedByName</c> y <c>note</c>.</summary>
public sealed class RecordEpicDeliveryValidator : AbstractValidator<RecordEpicDeliveryRequest>
{
    public RecordEpicDeliveryValidator()
    {
        RuleFor(request => request.AcceptedOn)
            .NotNull().WithMessage("Elige la fecha de la entrega.");
        RuleFor(request => request.AcceptedByName)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe quién aceptó la entrega.")
            .Must(name => name!.Trim().Length <= PhaseDelivery.AcceptedByNameMaxLength)
            .WithMessage($"El nombre admite hasta {PhaseDelivery.AcceptedByNameMaxLength} caracteres.")
            .WithoutNullCharacter("El nombre tiene un carácter no permitido.");
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= PhaseDelivery.NoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {PhaseDelivery.NoteMaxLength} caracteres.")
            .WithoutNullCharacter("La nota tiene un carácter no permitido.");
    }
}

public sealed record RecordEpicDeliveryCommand(
    Guid TenantId, Guid ProjectId, Guid EpicId, long ExpectedVersion, RecordEpicDeliveryRequest Request) : ICommand<ProjectBoardDto>;

/// <summary>
/// Registra la entrega de una fase (spec 2026-12-25, tarjeta 802) y, en la misma transacción, deja cobrables sus hitos. Orden: permiso de
/// gestionar (403), cuerpo (422 <c>validation.failed</c>), proyecto y épica 404, versión 412 y pausa 422, 409 <c>already_delivered</c> y el
/// agregado (422 <c>stories_open</c> y después la fecha posterior a hoy, el de la empresa). El 409 vive aquí porque
/// <see cref="ResourceConflictException"/> es de <c>BuildingBlocks.Application</c>. Quien entrega puede no tener membresía activa (queda sin
/// autor) ni <c>projects.billing.manage</c>: el cobro no depende de ese permiso y quien cobra se entera por el aviso. Devuelve el tablero.
/// </summary>
public sealed class RecordEpicDeliveryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    ITenantClock tenantClock,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectBoardComposer composer,
    IValidator<RecordEpicDeliveryRequest> validator)
    : ICommandHandler<RecordEpicDeliveryCommand, ProjectBoardDto>
{
    // Sólo nombres de campos, nunca sus valores.
    private static readonly string[] ChangedFields = ["acceptedOn", "acceptedByName", "note"];

    public async Task<ProjectBoardDto> HandleAsync(RecordEpicDeliveryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var epic = project.Epics.FirstOrDefault(candidate => candidate.Id == command.EpicId)
            ?? throw ProjectsNotFound.Epic(command.EpicId);
        ProjectBoardWriteGate.Ensure(project, command.ExpectedVersion);
        if (epic.IsDelivered)
        {
            throw new ResourceConflictException(ProjectsErrorCodes.EpicAlreadyDelivered, "That phase is already delivered.");
        }

        var memberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        var today = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).Today;
        var acceptedOn = command.Request.AcceptedOn!.Value;
        project.DeliverEpic(
            epic.Id, acceptedOn, command.Request.AcceptedByName!, command.Request.Note, memberId, today, now);
        var targets = await TargetsOfAsync(command.TenantId, project, epic, cancellationToken);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.EpicDeliveryRecorded,
            ProjectsAuditActions.Resources.Epic,
            epic.Id.ToString(),
            "success",
            ChangedFields,
            now);
        await writer.SaveDeliveryAsync(command.TenantId, project, targets, acceptedOn, memberId, now, cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }

    // Una épica creada en el proyecto no tiene fase cotizada: no se lee el plan. Si el plan falta o no se puede leer, lanza y no se guarda nada.
    private async Task<IReadOnlyList<ProjectChargeTarget>> TargetsOfAsync(
        Guid tenantId, Project project, ProjectEpic epic, CancellationToken cancellationToken)
    {
        if (epic.SourcePhaseId is not { } phaseId)
        {
            return [];
        }

        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        return ProjectPhaseMilestones.Of(plan, phaseId)
            .Select(milestone => ProjectChargeTarget.OfMilestone(plan, milestone))
            .ToList();
    }
}

public sealed record RevertEpicDeliveryCommand(Guid TenantId, Guid ProjectId, Guid EpicId, long ExpectedVersion)
    : ICommand<ProjectBoardDto>;

/// <summary>
/// Revierte la entrega de una fase (spec 2026-12-25, tarjeta 802). Orden: permiso de gestionar (403), proyecto y épica 404, versión 412, pausa
/// 422 y, ya bajo el candado del consecutivo, 409 <c>delivery_charged</c> si algún hito de la fase tiene un cobro vivo, lo haya creado la
/// entrega o no. Nunca anula ni borra un cobro: quien quiera revertir lo anula antes en «Cobros», con <c>projects.billing.manage</c>. Sin
/// entrega responde el tablero sin guardar ni auditar.
/// </summary>
public sealed class RevertEpicDeliveryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer,
    IProjectsAuditPublisher auditPublisher,
    ProjectBoardComposer composer)
    : ICommandHandler<RevertEpicDeliveryCommand, ProjectBoardDto>
{
    // Sólo nombres de campos, nunca sus valores.
    private static readonly string[] ChangedFields = ["acceptedOn", "acceptedByName", "note"];

    public async Task<ProjectBoardDto> HandleAsync(RevertEpicDeliveryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var epic = project.Epics.FirstOrDefault(candidate => candidate.Id == command.EpicId)
            ?? throw ProjectsNotFound.Epic(command.EpicId);
        ProjectBoardWriteGate.Ensure(project, command.ExpectedVersion);

        if (epic.IsDelivered)
        {
            IReadOnlyList<Guid> milestoneIds = [];
            if (epic.SourcePhaseId is { } phaseId)
            {
                var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
                milestoneIds = ProjectPhaseMilestones.Of(plan, phaseId).Select(milestone => milestone.Id).ToList();
            }

            var now = clock.UtcNow;
            await writer.SaveDeliveryRevertAsync(
                command.TenantId,
                project.Id,
                milestoneIds,
                () =>
                {
                    project.RevertEpicDelivery(epic.Id, now);
                    auditPublisher.Publish(
                        command.TenantId,
                        executionContext.SubjectId,
                        ProjectsAuditActions.EpicDeliveryReverted,
                        ProjectsAuditActions.Resources.Epic,
                        epic.Id.ToString(),
                        "success",
                        ChangedFields,
                        now);
                },
                cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}

/// <summary>Los hitos que la entrega de una fase deja cobrables (tarjeta 802). El único sitio que lo decide.</summary>
internal static class ProjectPhaseMilestones
{
    /// <summary>Primero se quitan los ids repetidos dejando el primero <b>del plan entero</b>, como al marcar a mano (un hito del líder puede
    /// traer el id de una fase opcional aceptada), y sólo después se filtra por disparador y fase. En el orden del plan.</summary>
    public static IReadOnlyList<ProjectsBillingMilestone> Of(ProjectsBillingPlan plan, Guid phaseId) =>
        plan.Milestones
            .DistinctBy(milestone => milestone.Id)
            .Where(milestone => milestone.Trigger == ProjectMilestoneTrigger.PhaseDelivery && milestone.PhaseId == phaseId)
            .ToList();
}
