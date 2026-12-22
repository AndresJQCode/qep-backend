using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record ChargeProjectMilestoneCommand(Guid TenantId, Guid ProjectId, Guid MilestoneId) : ICommand<ProjectChargeDto>;

public sealed record ChargeProjectSupportCommand(Guid TenantId, Guid ProjectId) : ICommand<ProjectChargeDto>;

/// <summary>Lo que se cobra: el hito o el soporte del plan congelado, con sus montos tal como la cotización los guardó. Nunca viene del cuerpo
/// de la petición ni se recalcula.</summary>
public sealed record ProjectChargeTarget(
    ProjectChargeKind Kind, string Concept, string Currency, ProjectChargeAmounts Amounts, Guid? MilestoneId)
{
    public const string SupportConcept = "Soporte";

    public static ProjectChargeTarget OfMilestone(ProjectsBillingPlan plan, ProjectsBillingMilestone milestone) =>
        new(ProjectChargeKind.Milestone, milestone.Name, plan.Currency, AmountsOf(milestone.Amounts), milestone.Id);

    public static ProjectChargeTarget OfSupport(ProjectsBillingPlan plan, ProjectsBillingAmounts support) =>
        new(ProjectChargeKind.Support, SupportConcept, plan.Currency, AmountsOf(support), null);

    private static ProjectChargeAmounts AmountsOf(ProjectsBillingAmounts amounts) =>
        new(amounts.Base, amounts.TaxableBase, amounts.ExemptBase, amounts.TaxAmount);
}

/// <summary>
/// Marca un hito del plan como cobrable (spec 2026-12-22, tarjeta 633). Orden: permiso de cobros (403), proyecto 404, hito en el plan (404
/// <c>projects.milestone.not_found</c>; también en un proyecto en blanco, que no tiene plan) y, en <see cref="ProjectChargeWriter"/>, el
/// consecutivo bajo candado, el cobro más reciente del hito (409 si está vivo), el alta, la auditoría y el guardado. No pide <c>If-Match</c> ni
/// sube la versión del proyecto, y se puede cobrar con el proyecto pausado (D-15). Cualquier disparador se marca a mano (CA-3).
/// </summary>
public sealed class ChargeProjectMilestoneHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer)
    : ICommandHandler<ChargeProjectMilestoneCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(ChargeProjectMilestoneCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        var milestone = plan.Milestones.FirstOrDefault(candidate => candidate.Id == command.MilestoneId)
            ?? throw ProjectsNotFound.Milestone(command.MilestoneId);

        return await writer.MarkAsync(command.TenantId, project, ProjectChargeTarget.OfMilestone(plan, milestone), cancellationToken);
    }
}

/// <summary>Marca el soporte posterior del plan como cobrable: el mismo orden que <see cref="ChargeProjectMilestoneHandler"/>. Un proyecto sin
/// soporte con precio (o en blanco) responde 404 <c>projects.milestone.not_found</c> (D-8); marcarlo dos veces es 409 como un hito (D-9).</summary>
public sealed class ChargeProjectSupportHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer)
    : ICommandHandler<ChargeProjectSupportCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(ChargeProjectSupportCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        var support = plan.Support ?? throw ProjectsNotFound.Support();

        return await writer.MarkAsync(command.TenantId, project, ProjectChargeTarget.OfSupport(plan, support), cancellationToken);
    }
}

/// <summary>
/// Escribe los cobros (spec 2026-12-22, tarjeta 633). Lo que marcar un hito, marcar el soporte y anular un hito pendiente comparten: la
/// transacción, el consecutivo y, <b>ya con el candado de la fila del contador</b>, la lectura del cobro más reciente. Ese orden es la
/// idempotencia: el segundo clic espera al commit del primero, ve su cobro y responde 409; los índices únicos parciales son sólo la red. Leer
/// el cobro antes de tomar el candado deja pasar dos clics a la vez. La auditoría va por <see cref="IProjectsAuditPublisher"/>, en el mismo
/// <c>SaveChanges</c> que el cambio (el <c>IAuditRecorder</c> acumula en el <c>DbContext</c> de Tenancy, que este guardado no persiste).
/// Devuelve el cobro armado por <see cref="ProjectChargeComposer"/>.
/// </summary>
public sealed class ProjectChargeWriter(
    IClock clock,
    IExecutionContext executionContext,
    IProjectsUnitOfWork unitOfWork,
    IProjectChargeRepository charges,
    IProjectChargeNumberGenerator numbers,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectChargeComposer composer)
{
    // Los nombres de los campos que cambian, nunca sus valores: ni los montos ni el motivo viajan a la auditoría.
    private static readonly string[] CreatedFields = ["number", "kind", "status", "concept", "amounts", "milestoneId"];

    public async Task<ProjectChargeDto> MarkAsync(
        Guid tenantId, Project project, ProjectChargeTarget target, CancellationToken cancellationToken)
    {
        // Quien marca puede no tener membresía activa: el cobro queda sin autor (D-16).
        var memberId = await caller.FindAsync(tenantId, cancellationToken);
        var now = clock.UtcNow;

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var number = await numbers.NextAsync(tenantId, cancellationToken);
        var latest = await FindLatestAsync(tenantId, project.Id, target, cancellationToken);
        if (latest is { Status: not ProjectChargeStatus.Voided })
        {
            throw AlreadyCharged();
        }

        var charge = ProjectCharge.Mark(
            tenantId, project.Id, number, target.Kind, target.Concept, target.Currency, target.Amounts, target.MilestoneId, memberId, now);
        charges.Add(charge);
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ChargeCreated,
            ProjectsAuditActions.Resources.Charge,
            charge.Id.ToString(),
            "success",
            CreatedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await composer.ComposeOneAsync(tenantId, project.Id, charge.Id, cancellationToken);
    }

    private Task<ProjectCharge?> FindLatestAsync(
        Guid tenantId, Guid projectId, ProjectChargeTarget target, CancellationToken cancellationToken) =>
        target.MilestoneId is { } milestoneId
            ? charges.FindLatestOfMilestoneAsync(tenantId, projectId, milestoneId, cancellationToken)
            : charges.FindLatestOfSupportAsync(tenantId, projectId, cancellationToken);

    private static ResourceConflictException AlreadyCharged() => new(
        ProjectsErrorCodes.ChargeMilestoneAlreadyCharged, "That milestone or the support already has a live charge.");
}
