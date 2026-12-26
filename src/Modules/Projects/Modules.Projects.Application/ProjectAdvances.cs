using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record WaiveProjectAdvanceCommand(Guid TenantId, Guid ProjectId, WaiveProjectAdvanceRequest Request) : ICommand<bool>;

/// <summary>El cuerpo de <c>POST …/advance-requirement/waive</c>: sólo el motivo.</summary>
public sealed record WaiveProjectAdvanceRequest(string? Reason);

/// <summary>El motivo de quitar la exigencia: la misma regla y el mismo texto que el de anular un cobro (<see cref="ProjectWriteRules.ChargeReason"/>).
/// La clave del 422 queda <c>reason</c>.</summary>
public sealed class WaiveProjectAdvanceValidator : AbstractValidator<WaiveProjectAdvanceRequest>
{
    public WaiveProjectAdvanceValidator() => RuleFor(request => request.Reason).ChargeReason();
}

/// <summary>Lo que el anticipo pendiente de un proyecto suma, para el tablero y para quitar la exigencia: el porcentaje y el monto
/// <b>antes de IVA</b> de los hitos del anticipo, también los ya pagados. <c>Percent</c> es el del plan unido (como <c>GET …/billing</c>):
/// <c>null</c> si algún hito se acordó por monto, salvo que una fase agregada después haya pedido recalcular (tarjeta 670), y entonces es el
/// recalculado. <c>Currency</c> es la del plan congelado en la cotización (tarjeta 702).</summary>
public sealed record ProjectPendingAdvance(decimal? Percent, decimal Amount, string Currency);

/// <summary>
/// La lectura del anticipo, en un solo sitio para que mover una historia, el tablero, la lista y quitar la exigencia vean lo mismo (spec
/// 2026-12-22, tarjeta 638). La regla vive en <see cref="ProjectAdvance.IsPending"/>; acá sólo se juntan sus tres datos: la exigencia en el plan
/// congelado de la cotización, la exigencia quitada y los hitos pagados. Nada se guarda como estado. Sin la exigencia no hay consultas de más:
/// no se leen cobros ni exigencias quitadas. La excepción es un proyecto terminado (tarjeta 835): el tablero y la lista no preguntan, porque ya no
/// se mueve ninguna historia, y <see cref="FindPendingAsync(Guid, Project, CancellationToken)"/> sigue respondiendo para quitar la exigencia.
/// </summary>
public sealed class ProjectAdvanceReader(
    ProjectBillingPlanReader planReader,
    IProjectChargeRepository charges,
    IProjectAdvanceWaiverRepository waivers)
{
    /// <summary>Lee el plan del proyecto (<see cref="ProjectBillingPlanReader"/>: uno en blanco no exige nada) y responde si espera el anticipo.</summary>
    public async Task<ProjectPendingAdvance?> FindPendingAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        return await FindPendingAsync(tenantId, project.Id, plan, cancellationToken);
    }

    /// <summary><c>null</c> si nada bloquea: la cotización no la exige, no tiene hito de anticipo, se quitó la exigencia o todos están pagados.</summary>
    public async Task<ProjectPendingAdvance?> FindPendingAsync(
        Guid tenantId, Guid projectId, ProjectsBillingPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var waiting = await WaitingAsync(tenantId, [(projectId, plan)], cancellationToken);
        if (!waiting.Contains(projectId))
        {
            return null;
        }

        var milestones = plan.AdvanceMilestones;
        return new ProjectPendingAdvance(
            milestones.Any(milestone => milestone.Percent is null) ? null : milestones.Sum(milestone => milestone.Percent!.Value),
            milestones.Sum(milestone => milestone.Amounts.Base),
            plan.Currency);
    }

    /// <summary>Los proyectos de la lista que esperan el anticipo, con una consulta de planes, una de exigencias quitadas y una de pagos para
    /// toda la lista, nunca una por fila. Una cotización sin plan congelado no tumba la lista: esa fila no espera nada (un proyecto en blanco
    /// tampoco), y uno terminado tampoco, porque ya no mueve historias (tarjeta 835).</summary>
    public async Task<IReadOnlySet<Guid>> ListWaitingAsync(
        Guid tenantId, IReadOnlyList<ProjectListRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        // Sólo los cotizados: un proyecto en blanco no tiene plan acordado y pedirlo leería la moneda de la empresa sin necesidad.
        var quoted = rows
            .Where(row => row.QuotationId is not null && !Project.IsFinishedStatus(row.Status))
            .Select(row => new ProjectBillingRef(row.Id, row.Name, row.QuotationId))
            .ToList();
        if (quoted.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var found = await planReader.ReadManyAsync(tenantId, quoted, cancellationToken);
        return await WaitingAsync(tenantId, found.Select(pair => (pair.Key, pair.Value)).ToList(), cancellationToken);
    }

    /// <summary>La única lectura del anticipo pendiente, para uno o para toda la lista (tarjeta 694): aplica la guarda (la cotización lo exige y
    /// tiene algún hito de anticipo), lee una vez las exigencias quitadas y una vez los pagos de los candidatos, y deja la decisión a
    /// <see cref="ProjectAdvance.IsPending"/>. Sin candidatos no hay consultas de exigencias quitadas ni de pagos.</summary>
    private async Task<IReadOnlySet<Guid>> WaitingAsync(
        Guid tenantId, IReadOnlyList<(Guid ProjectId, ProjectsBillingPlan Plan)> projectPlans, CancellationToken cancellationToken)
    {
        var candidates = projectPlans
            .Where(candidate => candidate.Plan.AdvanceRequired && candidate.Plan.AdvanceMilestones.Count > 0)
            .ToList();
        if (candidates.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var projectIds = candidates.Select(candidate => candidate.ProjectId).ToList();
        var waived = await waivers.ListProjectIdsAsync(tenantId, projectIds, cancellationToken);
        var paid = (await charges.ListPaidMilestonesAsync(tenantId, projectIds, cancellationToken))
            .GroupBy(row => row.ProjectId)
            .ToDictionary(group => group.Key, group => group.Select(row => row.MilestoneId).ToHashSet());
        return candidates
            .Where(candidate => ProjectAdvance.IsPending(
                candidate.Plan.AdvanceRequired,
                waived.Contains(candidate.ProjectId),
                candidate.Plan.AdvanceMilestones.Select(milestone => milestone.Id).ToList(),
                paid.GetValueOrDefault(candidate.ProjectId) ?? []))
            .Select(candidate => candidate.ProjectId)
            .ToHashSet();
    }
}

/// <summary>
/// Quita la exigencia del anticipo de un proyecto, con su motivo (spec 2026-12-22, tarjeta 638). Orden: permiso de cobros en esa empresa (403),
/// validador (422 <c>validation.failed</c> en <c>reason</c>), proyecto 404 y, si no espera el anticipo, 422 <c>advance_not_pending</c> (un
/// proyecto en blanco, una cotización sin la exigencia, ya pagado o ya quitada; sin campo). Después guarda la exigencia quitada y la auditoría
/// en el mismo <c>SaveChanges</c>. No pide <c>If-Match</c> ni sube la versión del proyecto: cobrar no choca con quien mueve historias. Se puede
/// con el proyecto pausado o terminado. Dos a la vez las separa la llave primaria de la tabla. El motivo se guarda en Proyectos y no viaja a la auditoría,
/// que sólo lleva nombres de campos. Responde 204.
/// </summary>
public sealed class WaiveProjectAdvanceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    ProjectAdvanceReader advances,
    IProjectAdvanceWaiverRepository waivers,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<WaiveProjectAdvanceRequest> validator)
    : ICommandHandler<WaiveProjectAdvanceCommand, bool>
{
    // Los nombres de los campos que cambian, nunca el motivo.
    private static readonly string[] ChangedFields = ["advanceRequirement", "advanceWaivedReason"];

    public async Task<bool> HandleAsync(WaiveProjectAdvanceCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        if (await advances.FindPendingAsync(command.TenantId, project, cancellationToken) is null)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.AdvanceNotPending, "The project is not waiting for an advance payment.");
        }

        var now = clock.UtcNow;
        // El validador ya garantizó que el motivo no es nulo ni vacío.
        waivers.Add(ProjectAdvanceWaiver.Create(command.TenantId, project.Id, command.Request.Reason!, now));
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ProjectAdvanceWaived,
            ProjectsAuditActions.Resources.Project,
            project.Id.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }
}
