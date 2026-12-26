using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record ChargeProjectMilestoneCommand(Guid TenantId, Guid ProjectId, Guid MilestoneId) : ICommand<ProjectChargeDto>;

public sealed record ChargeProjectSupportCommand(Guid TenantId, Guid ProjectId) : ICommand<ProjectChargeDto>;

/// <summary>El cuerpo de las dos rutas de anular: sólo el motivo.</summary>
public sealed record VoidProjectChargeRequest(string? Reason);

public sealed record VoidProjectMilestoneCommand(Guid TenantId, Guid ProjectId, Guid MilestoneId, VoidProjectChargeRequest Request)
    : ICommand<ProjectChargeDto>;

public sealed record VoidProjectChargeCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, VoidProjectChargeRequest Request) : ICommand<ProjectChargeDto>;

/// <summary>Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. El motivo es
/// obligatorio y de hasta <see cref="ProjectCharge.ReasonMaxLength"/> caracteres, medido recortado (D-17: el tope de Préstamos y de POS). La
/// clave del 422 queda <c>reason</c>.</summary>
public sealed class VoidProjectChargeValidator : AbstractValidator<VoidProjectChargeRequest>
{
    public VoidProjectChargeValidator() => RuleFor(request => request.Reason).ChargeReason();
}

/// <summary>El cobro que se va a cambiar y la versión que leyó el cliente: los cuatro datos que comparten anular, facturar, pagar y quitarlos
/// (tarjeta 687). Lo arma cada handler con el proyecto que ya cargó; <see cref="ProjectChargeWriter"/> busca el cobro por tenant, proyecto e id.</summary>
internal sealed record ProjectChargeReference(Guid TenantId, Project Project, Guid ChargeId, long ExpectedVersion);

/// <summary>Lo que se cobra: el hito o el soporte del plan congelado, con sus montos tal como la cotización los guardó. Nunca viene del cuerpo
/// de la petición ni se recalcula. <c>Issuer</c> (tarjeta 658) es la empresa que la cotización congeló, de donde sale la cuenta de la prefactura
/// sin otra consulta del plan.</summary>
internal sealed record ProjectChargeTarget(
    ProjectChargeKind Kind,
    string Concept,
    string Currency,
    ProjectChargeAmounts Amounts,
    Guid? MilestoneId,
    ProjectsBillingIssuer? Issuer,
    IReadOnlyList<ProjectTaxedBase>? TaxedBases)
{
    public const string SupportConcept = "Soporte";

    public static ProjectChargeTarget OfMilestone(ProjectsBillingPlan plan, ProjectsBillingMilestone milestone) =>
        new(
            ProjectChargeKind.Milestone, milestone.Name, plan.Currency, AmountsOf(milestone.Amounts), milestone.Id, plan.Issuer,
            milestone.Amounts.TaxedBases);

    public static ProjectChargeTarget OfSupport(ProjectsBillingPlan plan, ProjectsBillingAmounts support) =>
        new(ProjectChargeKind.Support, SupportConcept, plan.Currency, AmountsOf(support), null, plan.Issuer, support.TaxedBases);

    private static ProjectChargeAmounts AmountsOf(ProjectsBillingAmounts amounts) =>
        new(amounts.Base, amounts.TaxableBase, amounts.ExemptBase, amounts.TaxAmount);
}

/// <summary>Lo que cambia entre los dos borradores por horas (tarjetas 650 y 668): el tipo, la moneda, hasta qué día entran las horas y el inicio
/// del período (<c>null</c> sin período, en lo fuera del alcance).</summary>
internal sealed record ProjectDraftSpec(ProjectChargeKind Kind, string Currency, DateOnly Through, DateOnly? PeriodFrom)
{
    /// <summary>Sólo las horas de las historias fuera del alcance.</summary>
    public bool OutOfScopeOnly => Kind == ProjectChargeKind.OutOfScope;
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
/// Anula un hito que sigue pendiente (spec 2026-12-22, tarjeta 633). Orden: permiso de cobros (403), motivo (422 <c>validation.failed</c> en
/// <c>reason</c>), proyecto 404, hito en el plan 404 y, en <see cref="ProjectChargeWriter"/>, con el mismo candado que marcar: cobro vivo (409),
/// ya anulado (422 <c>already_voided</c>) o, sin cobro, el cobro que nace <c>Voided</c> con su motivo y los montos del hito (D-2). Responde 200
/// con ese cobro, que es lo que queda en <c>charges[]</c>.
/// </summary>
public sealed class VoidProjectMilestoneHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer,
    IValidator<VoidProjectChargeRequest> validator)
    : ICommandHandler<VoidProjectMilestoneCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(VoidProjectMilestoneCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        var milestone = plan.Milestones.FirstOrDefault(candidate => candidate.Id == command.MilestoneId)
            ?? throw ProjectsNotFound.Milestone(command.MilestoneId);

        return await writer.VoidMilestoneAsync(
            command.TenantId, project, ProjectChargeTarget.OfMilestone(plan, milestone), command.Request.Reason!, cancellationToken);
    }
}

/// <summary>
/// Anula un cobro (spec 2026-12-22, tarjeta 633). El endpoint exige <c>If-Match</c> (428) antes del handler. Orden: permiso de cobros (403),
/// motivo (422), proyecto 404, cobro 404 (la búsqueda va por tenant, proyecto e id), versión distinta 412 y el agregado: ya anulado, facturado
/// o pagado (422). Dos anulaciones a la vez las separa el token de concurrencia: la segunda es 412. Responde 200 con el cobro (D-13).
/// </summary>
public sealed class VoidProjectChargeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeWriter writer,
    IValidator<VoidProjectChargeRequest> validator)
    : ICommandHandler<VoidProjectChargeCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(VoidProjectChargeCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);

        return await writer.VoidChargeAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            command.Request.Reason!,
            cancellationToken);
    }
}

/// <summary>
/// Escribe los cobros (spec 2026-12-22, tarjetas 633 y 635). Lo que marcar un hito, marcar el soporte y anular un hito pendiente comparten: la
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
    IProjectRepository projects,
    IProjectChargeNumberGenerator numbers,
    ITimeEntryRepository timeEntries,
    IProjectsAuditPublisher auditPublisher,
    IProjectChargeEventPublisher events,
    IProjectBillingCutMarks cutMarks,
    ProjectsCaller caller,
    ProjectChargeComposer composer,
    ProjectPreInvoiceGenerator preInvoices,
    ProjectInvoiceGateReader gates,
    ClientPurchaseOrderWriter purchaseOrders)
{
    // Los nombres de los campos que cambian, nunca sus valores: ni los montos ni el motivo viajan a la auditoría.
    private static readonly string[] CreatedFields = ["number", "kind", "status", "concept", "amounts", "milestoneId"];

    private static readonly string[] DraftFields = ["number", "kind", "status", "concept", "periodFrom", "periodTo"];

    private static readonly string[] OutOfScopeDraftFields = ["number", "kind", "status", "concept"];

    private const string DraftConcept = "Horas trabajadas";

    private const string OutOfScopeConcept = "Fuera del alcance cotizado";

    private static readonly string[] VoidedMilestoneFields = ["number", "kind", "status", "concept", "amounts", "milestoneId", "voidReason"];

    private static readonly string[] VoidedFields = ["status", "voidReason", "voidedAt"];

    // Tarjeta 635: tampoco viajan el número, las fechas, la nota ni el motivo; el motivo de quitar la factura queda en el cobro.
    internal static readonly string[] InvoiceSetFields = [.. ProjectInvoiceFields.ContractNames(ProjectCharge.InvoicedFields)];

    internal static readonly string[] InvoiceRemovedFields =
        ["status", "invoiceNumber", "invoiceIssuedOn", "invoiceSource", "invoicedResponsibleMemberId", "invoiceRemovedReason", "invoiceRemovedAt"];

    // Los campos que cambian al marcar el pago y al quitarlo son los mismos.
    private static readonly string[] PaymentFields = ["status", "paidOn", "paymentNote"];

    // La prefactura (tarjeta 658): ni la cuenta, ni el comentario, ni el motivo viajan a la auditoría.
    internal static readonly string[] PreInvoiceRespondedFields = ["status", "respondedAt", "respondedBy", "comment"];

    private static readonly string[] PreInvoiceVoidedFields = ["status", "voidReason", "voidedAt"];

    internal Task<ProjectChargeDto> MarkAsync(
        Guid tenantId, Project project, ProjectChargeTarget target, CancellationToken cancellationToken) =>
        CreateUnderLockAsync(
            tenantId,
            project,
            target,
            whenLatestIsVoided: null,
            (number, memberId, now) => Mark(tenantId, project.Id, number, target, memberId, now),
            ProjectsAuditActions.ChargeCreated,
            ProjectsAuditActions.Resources.Charge,
            charge => charge.Id.ToString(),
            CreatedFields,
            cancellationToken,
            (charge, now) => AttachToMarkedChargeAsync(tenantId, project, target, charge, now, cancellationToken));

    /// <summary>El cobro que se marca desde lo que el plan dice del hito o del soporte.</summary>
    private static ProjectCharge Mark(
        Guid tenantId, Guid projectId, long number, ProjectChargeTarget target, Guid? memberId, DateTimeOffset now) =>
        ProjectCharge.Mark(
            tenantId, projectId, number, target.Kind, target.Concept, target.Currency, target.Amounts, target.MilestoneId, memberId, now,
            target.TaxedBases);

    /// <summary>Lo que un cobro que marca una persona (a mano o al entregar la fase) arrastra al nacer: la orden de compra que cubre su
    /// hito y la prefactura. Se llama <b>ya con el candado del consecutivo</b> y antes de agregar el cobro.</summary>
    private async Task AttachToMarkedChargeAsync(
        Guid tenantId,
        Project project,
        ProjectChargeTarget target,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await purchaseOrders.TakeMilestoneOrderAsync(tenantId, project.Id, charge, now, cancellationToken);
        await preInvoices.GenerateIfRequiredAsync(
            tenantId, project.QuotationId is not null, target.Issuer, charge, now, cancellationToken);
    }

    /// <summary>
    /// Crea el borrador por horas (tarjeta 650) con el mismo orden de candado que marcar: transacción, consecutivo y, ya con el candado, la lectura
    /// del borrador abierto (409 <c>draft_open</c>) y de las horas reclamables (422 <c>nothing_to_bill</c>). Cada hora se reclama subiendo su
    /// <c>Version</c> (<see cref="Project.ClaimTimeEntry"/>): una edición en vuelo y el reclamo no ganan los dos. El índice
    /// <c>IX_project_charges_open_draft</c> es la red.
    /// </summary>
    internal async Task<Guid> CreateDraftAsync(
        Guid tenantId, Project project, ProjectDraftSpec spec, CancellationToken cancellationToken)
    {
        var memberId = await caller.FindAsync(tenantId, cancellationToken);
        var now = clock.UtcNow;

        var charge = await CreateUnderNumberLockAsync(
            tenantId,
            token => ReadDraftSourceAsync(tenantId, project.Id, spec.Through, spec.OutOfScopeOnly, token),
            (number, seen) =>
            {
                if (seen.Open is { } open)
                {
                    throw new ProjectChargeDraftOpenException(open.Id);
                }

                if (seen.Hours.Count == 0)
                {
                    throw new ProjectsDomainException(
                        ProjectsErrorCodes.ChargeNothingToBill, "There are no unbilled billable hours up to that date.");
                }

                return StartDraft(tenantId, project, number, spec, memberId, seen, now);
            },
            created => auditPublisher.Publish(
                tenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.ChargeCreated,
                ProjectsAuditActions.Resources.Charge,
                created.Id.ToString(),
                "success",
                spec.PeriodFrom is null ? OutOfScopeDraftFields : DraftFields,
                now),
            cancellationToken);

        return charge!.Id;
    }

    /// <summary>
    /// Crea el borrador del corte mensual, como el sistema y sin ninguna petición (spec 2026-12-23, tarjeta 653): el mismo candado y el mismo
    /// cuerpo que <see cref="CreateDraftAsync"/>. <b>Ya con el candado</b> marca el corte como atendido y sólo entonces lee el borrador abierto y
    /// las horas hasta el día del corte. Devuelve <c>false</c> si otra réplica ya lo atendió, si hay un borrador abierto o si no hay horas: suelta
    /// la transacción sin confirmar (el número y la marca vuelven) y después deja el corte atendido fuera de ella, sin gastar un número. Si nace el
    /// borrador, la marca, el cobro, las horas reclamadas, la auditoría (actor sistema) y <see cref="ProjectsEventNames.CutReady"/> se confirman
    /// juntos. Si el proyecto ya no se cobra solo (cancelado, tarjeta 804), devuelve <c>false</c> <b>sin</b> marcar el corte. No usa
    /// <see cref="IExecutionContext"/> ni <see cref="ProjectsCaller"/>: el cobro queda sin autor.
    /// </summary>
    internal async Task<bool> CreateCutDraftAsync(
        Guid tenantId, Project project, ProjectDueCut due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(due);

        var frozen = false;
        var charge = await CreateUnderNumberLockAsync(
            tenantId,
            async token =>
            {
                // Cancelado mientras esperaba: ni borrador ni marca, para que al reabrir el corte siga pendiente.
                if (!await IsChargedAutomaticallyAsync(tenantId, project.Id, token))
                {
                    frozen = true;
                    return null;
                }

                return await cutMarks.TryHandleAsync(tenantId, project.Id, due.CutOn, now, token)
                    ? await ReadDraftSourceAsync(tenantId, project.Id, due.CutOn, outOfScopeOnly: false, token)
                    : null;
            },
            (number, seen) => seen is null || seen.Open is not null || seen.Hours.Count == 0
                ? null
                : StartDraft(
                    tenantId, project, number,
                    new ProjectDraftSpec(ProjectChargeKind.Executed, due.Currency, due.CutOn, due.PeriodFrom), null, seen, now),
            created =>
            {
                auditPublisher.PublishSystem(
                    tenantId, ProjectsAuditActions.ChargeCreated, ProjectsAuditActions.Resources.Charge, created.Id.ToString(), DraftFields, now);
                events.PublishCutReady(tenantId, project.Id, due.ProjectName, created.Id, due.CutOn, now);
            },
            cancellationToken);
        if (charge is not null)
        {
            return true;
        }

        // Fuera de la transacción deshecha: no hace nada si otra réplica ya lo marcó.
        if (!frozen)
        {
            await cutMarks.TryHandleAsync(tenantId, project.Id, due.CutOn, now, cancellationToken);
        }

        return false;
    }

    /// <summary>Ya con el candado del consecutivo, retiene la fila del proyecto y dice si todavía se le crean cobros solos (tarjeta 804): la
    /// página del proceso pudo leerse antes de una cancelación.</summary>
    private async Task<bool> IsChargedAutomaticallyAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await unitOfWork.HoldStatusAsync(tenantId, projectId, cancellationToken) is { } status && Project.IsChargedAutomatically(status);

    /// <summary>Lo que un alta de borrador mira ya con el candado del consecutivo: el borrador abierto, las horas reclamables hasta
    /// <paramref name="through"/> y el estado del cobro que cada una ya tenga.</summary>
    private async Task<DraftSource> ReadDraftSourceAsync(
        Guid tenantId, Guid projectId, DateOnly through, bool outOfScopeOnly, CancellationToken cancellationToken)
    {
        var open = await charges.FindOpenDraftAsync(tenantId, projectId, cancellationToken);
        var hours = await timeEntries.ListClaimableAsync(tenantId, projectId, through, outOfScopeOnly, cancellationToken);
        var claims = await timeEntries.FindChargeStatusesAsync(
            tenantId, hours.Where(hour => hour.ChargeId is not null).Select(hour => hour.ChargeId!.Value).Distinct().ToList(), cancellationToken);
        return new DraftSource(open, hours, claims);
    }

    /// <summary>El borrador con sus horas reclamadas, cada una subiendo su <c>Version</c>.</summary>
    private static ProjectCharge StartDraft(
        Guid tenantId,
        Project project,
        long number,
        ProjectDraftSpec spec,
        Guid? memberId,
        DraftSource source,
        DateTimeOffset now)
    {
        // Las dos fábricas comparten cuerpo: lo que reclama las horas es un solo camino.
        var draft = spec.PeriodFrom is { } periodFrom
            ? ProjectCharge.StartDraft(tenantId, project.Id, number, DraftConcept, spec.Currency, periodFrom, spec.Through, memberId, now)
            : ProjectCharge.StartOutOfScopeDraft(tenantId, project.Id, number, OutOfScopeConcept, spec.Currency, memberId, now);
        foreach (var hour in source.Hours)
        {
            ProjectChargeStatus? current =
                hour.ChargeId is { } claim && source.Claims.TryGetValue(claim, out var status) ? status : null;
            project.ClaimTimeEntry(hour, draft.Id, current, now);
        }

        return draft;
    }

    private sealed record DraftSource(
        ProjectCharge? Open, IReadOnlyList<TimeEntry> Hours, IReadOnlyDictionary<Guid, ProjectChargeStatus> Claims);

    /// <summary>Anula un hito pendiente, con el mismo candado del consecutivo que marcar (también ordena anular y marcar a la vez). Sólo se anula
    /// un hito que nadie ha tocado: con un cobro vivo es 409 (ya no está pendiente) y con uno ya anulado, 422.</summary>
    internal Task<ProjectChargeDto> VoidMilestoneAsync(
        Guid tenantId, Project project, ProjectChargeTarget target, string reason, CancellationToken cancellationToken)
    {
        var milestoneId = target.MilestoneId ?? throw new ArgumentException("Only a milestone can be voided without a charge.", nameof(target));
        return CreateUnderLockAsync(
            tenantId,
            project,
            target,
            whenLatestIsVoided: () => new ProjectsDomainException(ProjectsErrorCodes.ChargeAlreadyVoided, "The milestone is already voided."),
            (number, memberId, now) => ProjectCharge.BornVoided(
                tenantId, project.Id, number, target.Concept, target.Currency, target.Amounts, milestoneId, memberId, reason, now),
            ProjectsAuditActions.MilestoneVoided,
            ProjectsAuditActions.Resources.Milestone,
            _ => milestoneId.ToString(),
            VoidedMilestoneFields,
            cancellationToken);
    }

    /// <summary>
    /// Lo que marcar y anular un hito pendiente comparten, en el orden que exige <c>.claude/rules/projects.md</c>: transacción, <b>candado del
    /// consecutivo</b>, lectura del cobro más reciente (ya con el candado), 409 si está vivo, alta, auditoría y commit. <paramref name="whenLatestIsVoided"/>
    /// da el error si un cobro anulado también impide el alta (anular un hito ya anulado); <c>null</c> lo deja pasar (volver a marcar).
    /// </summary>
    private async Task<ProjectChargeDto> CreateUnderLockAsync(
        Guid tenantId,
        Project project,
        ProjectChargeTarget target,
        Func<ProjectsDomainException>? whenLatestIsVoided,
        Func<long, Guid?, DateTimeOffset, ProjectCharge> create,
        string auditAction,
        string auditResource,
        Func<ProjectCharge, string> auditResourceId,
        string[] auditFields,
        CancellationToken cancellationToken,
        Func<ProjectCharge, DateTimeOffset, Task>? alongside = null)
    {
        // Quien llama puede no tener membresía activa: el cobro queda sin autor (D-16).
        var memberId = await caller.FindAsync(tenantId, cancellationToken);
        var now = clock.UtcNow;

        var charge = await CreateUnderNumberLockAsync(
            tenantId,
            token => FindLatestAsync(tenantId, project.Id, target, token),
            (number, latest) =>
            {
                if (latest is { CanChargeAgain: false })
                {
                    throw AlreadyCharged();
                }

                if (latest is not null && whenLatestIsVoided is not null)
                {
                    throw whenLatestIsVoided();
                }

                return create(number, memberId, now);
            },
            created => auditPublisher.Publish(
                tenantId, executionContext.SubjectId, auditAction, auditResource, auditResourceId(created), "success", auditFields, now),
            cancellationToken,
            alongside is null ? null : created => alongside(created, now));

        // Sin transacción: el commit ya ocurrió y el cobro se arma ya guardado. decide nunca devuelve null en este camino.
        return await composer.ComposeOneAsync(tenantId, project, charge!.Id, cancellationToken);
    }

    /// <summary>
    /// El orden del candado de un alta de <b>un</b> cobro (tarjeta 697; el porqué, en <c>.claude/rules/projects.md</c>). La entrega de una
    /// fase, su reversión y el cierre (<see cref="SaveDeliveryAsync"/>, <see cref="SaveDeliveryRevertAsync"/> y <see cref="SaveClosingAsync"/>,
    /// tarjetas 802 y 804) toman el mismo candado por su cuenta, porque crean varios cobros o ninguno. El orden: abrir la
    /// transacción, <b>tomar el consecutivo</b> (deja bloqueada la fila del contador de la empresa), leer lo que se necesita (el cobro más
    /// reciente, o el borrador abierto y las horas: <typeparamref name="TSeen"/>) <b>ya con el candado</b>, decidir, agregar el cobro, dejar lo que publica (auditoría y evento), guardar y confirmar. Lo que cambia entre marcar a mano y el
    /// proceso por fecha entra como argumento: <paramref name="readLatest"/> (cómo se lee el más reciente), <paramref name="decide"/> (decide y crea;
    /// lanza para fallar o devuelve <c>null</c> para salir sin confirmar, y el número vuelve) y <paramref name="publish"/> (qué se publica).
    /// <paramref name="alongside"/> es lo que el cobro arrastra al nacer, en la misma transacción y después del candado de su consecutivo: la
    /// prefactura (tarjeta 658), que toma el suyo.
    /// </summary>
    private async Task<ProjectCharge?> CreateUnderNumberLockAsync<TSeen>(
        Guid tenantId,
        Func<CancellationToken, Task<TSeen>> readLatest,
        Func<long, TSeen, ProjectCharge?> decide,
        Action<ProjectCharge> publish,
        CancellationToken cancellationToken,
        Func<ProjectCharge, Task>? alongside = null)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var number = await numbers.NextAsync(tenantId, cancellationToken);
        var latest = await readLatest(cancellationToken);
        var charge = decide(number, latest);
        if (charge is null)
        {
            return null;
        }

        if (alongside is not null)
        {
            await alongside(charge);
        }

        charges.Add(charge);
        publish(charge);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return charge;
    }

    /// <summary>
    /// Deja cobrable un hito por fecha que ya venció, como el sistema y sin ninguna petición (spec 2026-12-22, tarjeta 640): el mismo candado que
    /// marcar a mano, en el mismo orden (transacción, consecutivo y sólo entonces la lectura del cobro del hito), pero con una regla distinta:
    /// <b>cualquier</b> cobro del hito, también anulado, lo deja como está. Tampoco cobra en un proyecto que ya no se cobra solo (cancelado,
    /// tarjeta 804): lo relee con la fila retenida, después del consecutivo. Marcar a mano deja volver a marcar un cobro anulado; el proceso no, porque
    /// lo que una persona anuló no se vuelve a marcar solo. Devuelve <c>false</c> si el hito ya tenía un cobro: suelta la transacción sin
    /// confirmar (el número vuelve) y no deja auditoría ni evento. Si no, guarda el cobro, su auditoría (actor sistema) y el evento
    /// <see cref="ProjectsEventNames.MilestoneDue"/> en un mismo <c>SaveChanges</c> y confirma: con dos réplicas la segunda espera el candado,
    /// ve el cobro de la primera y sale sin publicar nada. No usa <see cref="IExecutionContext"/> ni <see cref="ProjectsCaller"/>: fuera de una
    /// petición no hay sujeto, y el cobro queda sin autor (<c>CreatedByMemberId</c> nulo, D-16 de la 633). <paramref name="now"/> es el instante
    /// del tick: de él salen <c>CreatedAt</c>, la auditoría y el evento.
    /// </summary>
    internal async Task<bool> ChargeDueMilestoneAsync(
        Guid tenantId, ProjectDueMilestone due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        var target = due.Target;
        var milestoneId = target.MilestoneId ?? throw new ArgumentException("Only a milestone can be charged by date.", nameof(due));

        var charge = await CreateUnderNumberLockAsync(
            tenantId,
            async token => await IsChargedAutomaticallyAsync(tenantId, due.ProjectId, token)
                ? (Chargeable: true, Latest: await charges.FindLatestOfMilestoneAsync(tenantId, due.ProjectId, milestoneId, token))
                : (Chargeable: false, Latest: null),
            // Cualquier cobro del hito, también anulado, lo deja como está: lo que una persona anuló no se vuelve a marcar solo.
            (number, seen) => !seen.Chargeable || seen.Latest is not null
                ? null
                : Mark(tenantId, due.ProjectId, number, target, null, now),
            created =>
            {
                auditPublisher.PublishSystem(
                    tenantId, ProjectsAuditActions.ChargeCreated, ProjectsAuditActions.Resources.Charge, created.Id.ToString(), CreatedFields, now);
                events.PublishMilestoneDue(
                    tenantId, due.ProjectId, due.ProjectName, milestoneId, target.Concept, created.Id, due.DueOn, now);
            },
            cancellationToken,
            // Un proyecto con hito por fecha nació de una cotización.
            async created =>
            {
                await purchaseOrders.TakeMilestoneOrderAsync(tenantId, due.ProjectId, created, now, cancellationToken);
                await preInvoices.GenerateIfRequiredAsSystemAsync(
                    tenantId, quoted: true, target.Issuer, created, now, cancellationToken);
            });
        return charge is not null;
    }

    /// <summary>
    /// Guarda la entrega de una fase y, en la misma transacción, deja cobrables sus hitos (spec 2026-12-25, tarjeta 802). Sin hitos sólo
    /// guarda. Con hitos, el mismo orden que marcar a mano: transacción, <b>candado del consecutivo</b> (sin gastar número) y sólo entonces la
    /// lectura del cobro de cada hito. Se cobra el que no tiene cobro o cuyo cobro se marcó y después se anuló
    /// (<see cref="ProjectCharge.CanChargeOnDelivery"/>), todos o ninguno, con un solo guardado. El aviso sale con la fecha de aceptación como
    /// <c>dueOn</c>, porque quien entrega puede no ser quien cobra.
    /// </summary>
    internal async Task SaveDeliveryAsync(
        Guid tenantId,
        Project project,
        IReadOnlyList<ProjectChargeTarget> targets,
        DateOnly acceptedOn,
        Guid? memberId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (targets.Count == 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await numbers.LockAsync(tenantId, cancellationToken);
        await ChargeMilestonesAsync(tenantId, project, targets, acceptedOn, memberId, now, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Guarda el cierre de un proyecto y, en la misma transacción, deja cobrables sus hitos de cierre (tarjeta 804). El orden de candados:
    /// <b>consecutivo</b> (sólo con hitos) y después la <b>fila del proyecto</b>; ya con ella <paramref name="close"/> aplica el cierre al
    /// agregado, así que ningún tiempo en vuelo se cuela. La regla de qué hito se cobra es la de la entrega; el aviso sale con la fecha de cierre
    /// como <c>dueOn</c>.
    /// </summary>
    internal async Task SaveClosingAsync(
        Guid tenantId,
        Project project,
        IReadOnlyList<ProjectChargeTarget> targets,
        DateOnly closedOn,
        Guid? memberId,
        DateTimeOffset now,
        Func<CancellationToken, Task> close,
        CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (targets.Count > 0)
        {
            await numbers.LockAsync(tenantId, cancellationToken);
        }

        await unitOfWork.LockStatusAsync(tenantId, project.Id, cancellationToken);
        await close(cancellationToken);
        if (targets.Count > 0)
        {
            await ChargeMilestonesAsync(tenantId, project, targets, closedOn, memberId, now, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Ya con el candado del consecutivo, marca los hitos de <paramref name="targets"/> que un hecho del proyecto cobra
    /// (<see cref="ProjectCharge.IsChargedOnEvent"/>), con su orden de compra, su prefactura, su auditoría y su aviso. No guarda.</summary>
    private async Task ChargeMilestonesAsync(
        Guid tenantId,
        Project project,
        IReadOnlyList<ProjectChargeTarget> targets,
        DateOnly dueOn,
        Guid? memberId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var pending = new List<(ProjectChargeTarget Target, Guid MilestoneId)>();
        foreach (var target in targets)
        {
            var milestoneId = target.MilestoneId ?? throw new ArgumentException("Only milestones are charged on an event.", nameof(targets));
            var latest = await charges.FindLatestOfMilestoneAsync(tenantId, project.Id, milestoneId, cancellationToken);
            if (ProjectCharge.IsChargedOnEvent(latest))
            {
                pending.Add((target, milestoneId));
            }
        }

        foreach (var (target, milestoneId) in pending)
        {
            var number = await numbers.NextAsync(tenantId, cancellationToken);
            var charge = Mark(tenantId, project.Id, number, target, memberId, now);
            await AttachToMarkedChargeAsync(tenantId, project, target, charge, now, cancellationToken);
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
            events.PublishMilestoneDue(tenantId, project.Id, project.Name, milestoneId, target.Concept, charge.Id, dueOn, now);
        }
    }

    /// <summary>
    /// Guarda la reversión de una entrega (tarjeta 802): <paramref name="revert"/> la aplica al agregado. Con hitos, bajo el mismo candado del
    /// consecutivo que marcar a mano, y sólo si ninguno tiene un cobro vivo; si alguno lo tiene, 409 <c>delivery_charged</c> sin haber tocado
    /// nada. Ningún cobro se anula ni se borra.
    /// </summary>
    internal async Task SaveDeliveryRevertAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, Action revert, CancellationToken cancellationToken)
    {
        if (milestoneIds.Count == 0)
        {
            revert();
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await numbers.LockAsync(tenantId, cancellationToken);
        if ((await charges.ListLiveMilestonesAsync(tenantId, projectId, milestoneIds, cancellationToken)).Count > 0)
        {
            throw new ResourceConflictException(
                ProjectsErrorCodes.EpicDeliveryCharged, "The delivery already has a charge. Void it before reverting.");
        }

        revert();
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private void PublishPreInvoice(
        Guid tenantId, string action, ProjectPreInvoice preInvoice, string[] fields, DateTimeOffset now) =>
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            action,
            ProjectsAuditActions.Resources.PreInvoice,
            preInvoice.Id.ToString(),
            "success",
            fields,
            now);

    /// <summary>Anula un cobro: 404 si no es de ese proyecto, 412 si la versión que el cliente leyó ya no es la suya y, después, la regla del
    /// agregado. El token de concurrencia de <c>version</c> separa dos anulaciones a la vez. En el mismo guardado suelta las horas que el cobro
    /// reclama (tarjeta 651), subiendo su <c>Version</c>; no mira el tipo: uno de hito no tiene horas y no suelta nada. Las líneas congeladas se
    /// quedan.</summary>
    internal Task<ProjectChargeDto> VoidChargeAsync(
        ProjectChargeReference reference, string reason, CancellationToken cancellationToken)
    {
        // La vigente se mira antes de anular: con el cobro anulado ya no lo está.
        ProjectPreInvoice? live = null;
        return ChangeUnderInvoicingLockAsync(reference, gate => ApplyChargeAsync(
            reference,
            (charge, now) =>
            {
                live = charge.PreInvoices.FirstOrDefault(preInvoice => preInvoice.IsLive);
                charge.Void(reason, gate, now);
                return true;
            },
            ProjectsAuditActions.ChargeVoided,
            VoidedFields,
            cancellationToken,
            async (charge, now) =>
            {
                if (live is not null)
                {
                    PublishPreInvoice(reference.TenantId, ProjectsAuditActions.PreInvoiceVoided, live, PreInvoiceVoidedFields, now);
                }

                foreach (var entry in await timeEntries.ListByChargeForUpdateAsync(reference.TenantId, charge.Id, cancellationToken))
                {
                    reference.Project.ReleaseTimeEntry(entry, charge.Id, now);
                }
            }), cancellationToken);
    }

    /// <summary>Genera la prefactura que pide una persona (tarjeta 658): 404 y 412 antes de abrir la transacción, y el número se pide dentro de
    /// ella para que vuelva si el agregado la rechaza.</summary>
    internal async Task<ProjectChargeDto> GeneratePreInvoiceAsync(
        ProjectChargeReference reference, ProjectsBillingIssuer? issuer, CancellationToken cancellationToken)
    {
        var (tenantId, project, _, _) = reference;
        var charge = await FindExpectedAsync(charges, reference, cancellationToken);
        var now = clock.UtcNow;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            await preInvoices.GenerateOnDemandAsync(
                tenantId, project.QuotationId is not null, issuer, charge, now, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return await composer.ComposeOneAsync(tenantId, project, charge.Id, cancellationToken);
    }

    /// <summary>La respuesta que registra una persona del equipo.</summary>
    internal Task<ProjectChargeDto> RespondPreInvoiceAsync(
        ProjectChargeReference reference, ProjectPreInvoiceAnswer answer, string? comment, CancellationToken cancellationToken) =>
        ChangePreInvoiceAsync(
            reference,
            (charge, now) => charge.RespondPreInvoice(answer, comment, ProjectPreInvoiceResponder.Member, now),
            ProjectsAuditActions.PreInvoiceResponded,
            PreInvoiceRespondedFields,
            cancellationToken);

    /// <summary>Anula a mano la prefactura vigente, con el candado del cobro (tarjeta 740): sin él, emitir la factura y anular la prefactura
    /// aceptada a la vez dejarían las dos cosas.</summary>
    internal Task<ProjectChargeDto> VoidPreInvoiceAsync(
        ProjectChargeReference reference, string reason, CancellationToken cancellationToken) =>
        ChangeUnderInvoicingLockAsync(
            reference,
            gate => ApplyPreInvoiceAsync(
                reference,
                (charge, now) => charge.VoidPreInvoice(reason, gate, now),
                ProjectsAuditActions.PreInvoiceVoided,
                PreInvoiceVoidedFields,
                cancellationToken),
            cancellationToken);

    private async Task<ProjectChargeDto> ChangePreInvoiceAsync(
        ProjectChargeReference reference,
        Action<ProjectCharge, DateTimeOffset> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken)
    {
        var (tenantId, project, chargeId, _) = reference;
        await ApplyPreInvoiceAsync(reference, change, auditAction, auditFields, cancellationToken);
        return await composer.ComposeOneAsync(tenantId, project, chargeId, cancellationToken);
    }

    /// <summary>Lo que responder y anular la prefactura comparten: 404, 412, la regla del agregado, auditoría y guardado. Lo que se audita es la
    /// prefactura vigente, que es la de número mayor.</summary>
    private async Task ApplyPreInvoiceAsync(
        ProjectChargeReference reference,
        Action<ProjectCharge, DateTimeOffset> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken)
    {
        var charge = await FindExpectedAsync(charges, reference, cancellationToken);
        var now = clock.UtcNow;
        change(charge, now);
        PublishPreInvoice(reference.TenantId, auditAction, charge.LatestPreInvoice!, auditFields, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Escribe o corrige la factura hecha por fuera (spec 2026-12-22, tarjeta 635): 404, 412 y la regla del agregado. Los mismos valores
    /// responden 200 sin versión nueva ni auditoría. El responsable que se congela se lee ya con el candado (tarjeta 817): el proyecto que
    /// cargó el handler puede ser el de antes de esperarlo.</summary>
    internal Task<ProjectChargeDto> SetInvoiceAsync(
        ProjectChargeReference reference, string number, DateOnly issuedOn, CancellationToken cancellationToken) =>
        ChangeUnderInvoicingLockAsync(
            reference,
            async gate =>
            {
                var responsible = await projects.FindResponsibleAsync(reference.TenantId, reference.Project.Id, cancellationToken)
                    ?? throw ProjectsNotFound.Project(reference.Project.Id);
                await ApplyChargeAsync(
                    reference,
                    (charge, now) => ProjectInvoiceFields.ContractNames(charge.SetInvoice(number, issuedOn, responsible, gate, now)),
                    ProjectsAuditActions.ChargeInvoiceSet,
                    cancellationToken);
            },
            cancellationToken);

    /// <summary>Lo que cambia un cobro según su factura electrónica vigente: abre la transacción, toma el candado del cobro y, ya con él, lee el
    /// gate (tarjeta 677), así la emisión que estaba en curso ya confirmó su factura y se ve. <paramref name="apply"/> lee el cobro después: si la
    /// orden de compra se anula en medio, llega con otra versión y es 412. La respuesta se arma ya confirmado.</summary>
    private Task<ProjectChargeDto> ChangeUnderInvoicingLockAsync(
        ProjectChargeReference reference, Func<ProjectInvoiceGate, Task> apply, CancellationToken cancellationToken) =>
        UnderInvoicingLockAsync(
            reference,
            async () => await apply(
                await gates.ReadAsync(reference.TenantId, reference.Project.Id, [reference.ChargeId], cancellationToken)),
            cancellationToken);

    /// <summary>La transacción y el candado del cobro alrededor de <paramref name="apply"/>, para quien no necesita el gate.</summary>
    private async Task<ProjectChargeDto> UnderInvoicingLockAsync(
        ProjectChargeReference reference, Func<Task> apply, CancellationToken cancellationToken)
    {
        var (tenantId, project, chargeId, _) = reference;
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockChargeInvoicingAsync(tenantId, chargeId, cancellationToken);
        await apply();
        await transaction.CommitAsync(cancellationToken);
        return await composer.ComposeOneAsync(tenantId, project, chargeId, cancellationToken);
    }

    /// <summary>Quita la factura escrita a mano con su motivo, que queda guardado en el cobro (la auditoría sólo lleva nombres de campos).</summary>
    internal Task<ProjectChargeDto> RemoveInvoiceAsync(
        ProjectChargeReference reference, string reason, CancellationToken cancellationToken) =>
        ChangeChargeAsync(
            reference,
            (charge, now) =>
            {
                charge.RemoveInvoice(reason, now);
                return true;
            },
            ProjectsAuditActions.ChargeInvoiceRemoved,
            InvoiceRemovedFields,
            cancellationToken);

    /// <summary>Marca o corrige el pago. <paramref name="today"/> es el «hoy» de la zona de la empresa; la fecha futura la rechaza el agregado.
    /// Con el candado del cobro (tarjeta 753): la anulación que iba en curso ya confirmó y se ve, y un cobro cuya factura quedó anulada y
    /// todavía no se suelta no se paga.</summary>
    internal Task<ProjectChargeDto> SetPaymentAsync(
        ProjectChargeReference reference, DateOnly paidOn, string? note, DateOnly today, CancellationToken cancellationToken) =>
        UnderInvoicingLockAsync(
            reference,
            async () =>
            {
                var annulled = await gates.ListAnnulledNumbersAsync(reference.TenantId, reference.ChargeId, cancellationToken);
                await ApplyChargeAsync(
                    reference,
                    (charge, now) =>
                    {
                        charge.EnsureInvoiceInForce(annulled);
                        return charge.SetPayment(paidOn, note, today, now);
                    },
                    ProjectsAuditActions.ChargePaymentSet,
                    PaymentFields,
                    cancellationToken);
            },
            cancellationToken);

    /// <summary>Quita el pago; si el cobro ya estaba facturado y sin pago no cambia nada y no audita. Un anticipo que un cobro vigente ya descontó
    /// no se suelta (tarjeta 655). Los cobros se leen aparte del que se cambia, y la lista sólo sirve si el anticipo está en ella en la versión que
    /// mandó el cliente: confirmar un descuento la sube, así que uno confirmado entre las dos lecturas es 412 aunque el cliente adivine la
    /// nueva.</summary>
    internal async Task<ProjectChargeDto> RemovePaymentAsync(ProjectChargeReference reference, CancellationToken cancellationToken)
    {
        var all = await charges.ListByProjectAsync(reference.TenantId, reference.Project.Id, cancellationToken);
        return await ChangeChargeAsync(
            reference,
            (charge, now) => all.Any(listed => listed.Id == charge.Id && listed.Version == reference.ExpectedVersion)
                ? charge.RemovePayment(ProjectAdvance.IsInUse(charge.Id, all), now)
                : throw ChargeChanged(),
            ProjectsAuditActions.ChargePaymentRemoved,
            PaymentFields,
            cancellationToken);
    }

    /// <summary>
    /// Lo que anular, facturar, pagar y quitarlos comparten, en el orden del spec: cobro 404 (la búsqueda va por tenant, proyecto e id), versión
    /// distinta 412, la regla del agregado (que falla antes de tocar nada) y, sólo si algo cambió, auditoría y guardado en el mismo
    /// <c>SaveChanges</c>. <paramref name="change"/> devuelve <c>false</c> si el cobro ya estaba como se pidió. No toma el candado del
    /// consecutivo: aquí no nace ningún cobro, y dos escrituras a la vez las separa el token de concurrencia de <c>version</c>.
    /// <paramref name="alongside"/> es lo que el cambio arrastra y necesita leer antes de guardar (soltar horas al anular).
    /// </summary>
    private async Task<ProjectChargeDto> ChangeChargeAsync(
        ProjectChargeReference reference,
        Func<ProjectCharge, DateTimeOffset, bool> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken,
        Func<ProjectCharge, DateTimeOffset, Task>? alongside = null)
    {
        var (tenantId, project, chargeId, _) = reference;
        await ApplyChargeAsync(reference, change, auditAction, auditFields, cancellationToken, alongside);
        return await composer.ComposeOneAsync(tenantId, project, chargeId, cancellationToken);
    }

    /// <summary><see cref="ChangeChargeAsync"/> sin componer la respuesta, para quien primero tiene que confirmar su transacción.</summary>
    private Task ApplyChargeAsync(
        ProjectChargeReference reference,
        Func<ProjectCharge, DateTimeOffset, bool> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken,
        Func<ProjectCharge, DateTimeOffset, Task>? alongside = null) =>
        ApplyChargeAsync(
            reference,
            (charge, now) => change(charge, now) ? auditFields : [],
            auditAction,
            cancellationToken,
            alongside);

    /// <summary>Como la anterior, para el cambio que dice qué campos tocó: <paramref name="change"/> devuelve sus nombres y, con la lista
    /// vacía, no audita ni guarda.</summary>
    private async Task ApplyChargeAsync(
        ProjectChargeReference reference,
        Func<ProjectCharge, DateTimeOffset, IReadOnlyCollection<string>> change,
        string auditAction,
        CancellationToken cancellationToken,
        Func<ProjectCharge, DateTimeOffset, Task>? alongside = null)
    {
        var (tenantId, _, _, _) = reference;
        var charge = await FindExpectedAsync(charges, reference, cancellationToken);

        var now = clock.UtcNow;
        var changed = change(charge, now);
        if (changed.Count > 0)
        {
            if (alongside is not null)
            {
                await alongside(charge, now);
            }

            auditPublisher.Publish(
                tenantId,
                executionContext.SubjectId,
                auditAction,
                ProjectsAuditActions.Resources.Charge,
                charge.Id.ToString(),
                "success",
                changed,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>El cobro que se va a cambiar, con seguimiento: 404 si no es de ese proyecto y 412 si la versión que leyó el cliente ya no es la
    /// suya. El mismo orden para anular, facturar, pagar y para las escrituras del borrador (<see cref="ProjectChargeDraftWriter"/>).</summary>
    internal static async Task<ProjectCharge> FindExpectedAsync(
        IProjectChargeRepository charges, ProjectChargeReference reference, CancellationToken cancellationToken)
    {
        var (tenantId, project, chargeId, expectedVersion) = reference;
        var charge = await charges.FindAsync(tenantId, project.Id, chargeId, cancellationToken)
            ?? throw ProjectsNotFound.Charge(chargeId);
        return charge.Version == expectedVersion ? charge : throw ChargeChanged();
    }

    private static RequestConcurrencyException ChargeChanged() =>
        new("concurrency.conflict", "The charge changed after it was loaded.");

    private Task<ProjectCharge?> FindLatestAsync(
        Guid tenantId, Guid projectId, ProjectChargeTarget target, CancellationToken cancellationToken) =>
        target.MilestoneId is { } milestoneId
            ? charges.FindLatestOfMilestoneAsync(tenantId, projectId, milestoneId, cancellationToken)
            : charges.FindLatestOfSupportAsync(tenantId, projectId, cancellationToken);

    private static ResourceConflictException AlreadyCharged() => new(
        ProjectsErrorCodes.ChargeMilestoneAlreadyCharged, "That milestone or the support already has a live charge.");
}

/// <summary>Los nombres con los que viajan a la auditoría los campos de la factura de un cobro. Son propios de la auditoría: la respuesta del
/// cobro no los trae así.</summary>
internal static class ProjectInvoiceFields
{
    public static IReadOnlyCollection<string> ContractNames(IReadOnlyList<ProjectInvoiceField> fields) =>
        fields.Select(field => field switch
        {
            ProjectInvoiceField.Status => "status",
            ProjectInvoiceField.Number => "invoiceNumber",
            ProjectInvoiceField.IssuedOn => "invoiceIssuedOn",
            ProjectInvoiceField.Source => "invoiceSource",
            ProjectInvoiceField.InvoicedResponsible => "invoicedResponsibleMemberId",
            _ => throw new ArgumentOutOfRangeException(nameof(fields), field, "The field has no contract name."),
        }).ToList();
}
