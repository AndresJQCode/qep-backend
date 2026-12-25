using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>Lo que la página <c>/cotizacion/{slug}</c> muestra del token del correo. Es una lectura, pero viaja por <c>POST</c>: el
/// token va en el cuerpo, nunca en la ruta.</summary>
public sealed record LookupPublicProjectQuotationQuery(string? TenantSlug, string? Token) : IQuery<PublicProjectQuotationDto>;

/// <summary>El cliente aprueba la cotización de proyecto desde el enlace del correo (spec 2026-12-15 de envío, D-5).</summary>
public sealed record ApprovePublicProjectQuotationCommand(
    string? TenantSlug, string? Token, IReadOnlyList<Guid>? AcceptedOptionalPhaseIds) : ICommand<PublicProjectQuotationDto>;

/// <summary>Las fases aceptadas viajan completas, sin ids vacíos ni repetidos (la misma regla de aprobar a mano). El token <b>no</b> se
/// valida acá: un token mal formado es el 404 uniforme, no un 422 que diga «la forma está mal».</summary>
public sealed class ApprovePublicProjectQuotationValidator : AbstractValidator<ApprovePublicProjectQuotationCommand>
{
    public ApprovePublicProjectQuotationValidator() =>
        RuleFor(command => command.AcceptedOptionalPhaseIds).MustBeTheAcceptedOptionalPhases();
}

/// <summary>El total que quedaría al aprobar por el enlace con esas fases opcionales (tarjeta 529). Es una lectura, pero viaja por
/// <c>POST</c>: el token va en el cuerpo, nunca en la ruta.</summary>
public sealed record PreviewPublicProjectQuotationQuery(
    string? TenantSlug, string? Token, IReadOnlyList<Guid>? AcceptedOptionalPhaseIds) : IQuery<PublicProjectQuotationPreviewDto>;

/// <summary>La misma regla de las fases que aprobar por el enlace. El token <b>no</b> se valida: mal formado es el 404 uniforme.</summary>
public sealed class PreviewPublicProjectQuotationValidator : AbstractValidator<PreviewPublicProjectQuotationQuery>
{
    public PreviewPublicProjectQuotationValidator() =>
        RuleFor(query => query.AcceptedOptionalPhaseIds).MustBeTheAcceptedOptionalPhases();
}

/// <summary>
/// El enlace de aprobación del correo, resuelto (spec 2026-12-15 de envío, D-3; calco de <c>SupportPublicSurveys</c>). Se busca por el
/// SHA-256 del token en la base, filtrada por la empresa del slug: el token nunca se compara en memoria y uno de otra empresa no
/// aparece. Un token mal formado, uno que no existe, uno de otra empresa, una empresa inactiva o sin el módulo y una cotización que ya
/// no existe o no es de plan responden lo mismo, por un solo método (<see cref="ProjectPublicResolver.ApprovalNotFound"/>). El token
/// nunca va a un log, a la auditoría, al historial ni a un evento.
/// </summary>
public sealed class PublicProjectApprovals(
    ProjectPublicResolver resolver,
    IProjectApprovalLinkRepository links,
    IQuotationRepository quotations,
    IQuotationCustomerLookup customers,
    ITenantDirectory tenantDirectory,
    ITenantClock tenantClock,
    IProjectQuotationBranding branding,
    IQuotationsUnitOfWork unitOfWork)
{
    // Cuántos choques seguidos se deciden de nuevo antes del 412, para aprobar, pedir cambios y rechazar.
    private const int SaveAttempts = 3;

    /// <summary>La empresa del slug, el enlace del token y la cotización a la que apunta, o el 404. Con <paramref name="tracked"/> el
    /// enlace y la cotización quedan rastreados (quien aprueba los va a guardar); sin él, son sólo lectura.</summary>
    public async Task<(ProjectPublicTenant Tenant, ProjectApprovalLink Link, Quotation Quotation)> FindAsync(
        string? tenantSlug, string? token, bool tracked, CancellationToken cancellationToken)
    {
        var tenant = await resolver.ServedTenantAsync(tenantSlug, cancellationToken);
        if (!PublicLinkTokens.IsWellFormed(token))
        {
            throw ProjectPublicResolver.ApprovalNotFound();
        }

        var hash = PublicLinkTokens.HashOf(token!);
        var link = (tracked
                ? await links.FindByTokenHashAsync(tenant.TenantId, hash, cancellationToken)
                : await links.FindUntrackedByTokenHashAsync(tenant.TenantId, hash, cancellationToken))
            ?? throw ProjectPublicResolver.ApprovalNotFound();
        var quotationId = link.QuotationId;
        var quotation = (tracked
                ? await quotations.FindAsync(tenant.TenantId, quotationId, cancellationToken)
                : await quotations.FindUntrackedAsync(tenant.TenantId, quotationId, cancellationToken))
            is { HasProjectPlan: true } found
            ? found
            : throw ProjectPublicResolver.ApprovalNotFound();
        return (tenant, link, quotation);
    }

    /// <summary>
    /// El enlace y la cotización se leen en dos consultas: si otra aprobación o un comentario por este mismo enlace confirman en medio,
    /// se ven juntos un enlace viejo y una cotización nueva, y parece cerrado. Antes de decirlo se relee una vez, con el mismo
    /// <paramref name="tracked"/>: quien va a guardar necesita las entidades rastreadas. Con rastreo se suelta primero lo leído, o EF
    /// devolvería las instancias viejas.
    /// </summary>
    public async Task<(ProjectPublicTenant Tenant, ProjectApprovalLink Link, Quotation Quotation)> FindSettledAsync(
        string? tenantSlug, string? token, bool tracked, CancellationToken cancellationToken)
    {
        var found = await FindAsync(tenantSlug, token, tracked, cancellationToken);
        if (found.Link.Approved(found.Quotation)
            || found.Link.Rejected(found.Quotation)
            || found.Link.IsOpenFor(found.Quotation))
        {
            return found;
        }

        if (tracked)
        {
            unitOfWork.DiscardPendingChanges();
        }

        return await FindAsync(tenantSlug, token, tracked, cancellationToken);
    }

    /// <summary>
    /// Corre <paramref name="attempt"/> (leer, decidir y guardar) y, si el guardado choca por la versión, descarta lo pendiente y
    /// decide de nuevo encima de lo que quedó: si el enlace ya se cerró, el intento siguiente no escribe y responde lo que corresponda.
    /// Tras <see cref="SaveAttempts"/> choques con el enlace todavía abierto sale el 412, porque decir «cerrada» sería falso.
    /// </summary>
    internal async Task<PublicProjectQuotationDto> RetryOnCollisionAsync(
        string? tenantSlug, string? token, Func<Task<PublicProjectQuotationDto>> attempt, CancellationToken cancellationToken)
    {
        for (var collisions = 1; ; collisions++)
        {
            try
            {
                return await attempt();
            }
            catch (RequestConcurrencyException)
            {
                unitOfWork.DiscardPendingChanges();
                if (collisions >= SaveAttempts)
                {
                    var (_, link, quotation) =
                        await FindSettledAsync(tenantSlug, token, tracked: false, cancellationToken);
                    if (link.IsOpenFor(quotation))
                    {
                        throw;
                    }
                }
            }
        }
    }

    /// <summary>
    /// El calendario de la empresa, y el 409 si la vigencia ya pasó (<see cref="Quotation.IsPastValidity"/>): una <c>Expired</c>, o una
    /// que sigue enviada porque el barrido de vencimiento todavía no la marcó, así que el enlace no deja aprobarla. El día en que vence
    /// todavía vale; una ya aprobada no se toca.
    /// </summary>
    public async Task<TenantCalendar> EnsureStillValidAsync(
        ProjectPublicTenant tenant, Quotation quotation, CancellationToken cancellationToken)
    {
        var calendar = await tenantClock.GetAsync(tenant.TenantId, cancellationToken);
        if (quotation.IsPastValidity(calendar.Today))
        {
            throw Closed();
        }

        return calendar;
    }

    /// <summary>
    /// El paso que comparten aprobar por el enlace y su vista previa: el enlace tiene que estar abierto para esta versión (el 409 sin
    /// motivo si no) y la vigencia no puede haber pasado. Devuelve el calendario de la empresa, con el «hoy» que usa la aprobación.
    /// </summary>
    public async Task<TenantCalendar> EnsureOpenAsync(
        ProjectPublicTenant tenant, ProjectApprovalLink link, Quotation quotation, CancellationToken cancellationToken)
    {
        if (!link.IsOpenFor(quotation))
        {
            throw Closed();
        }

        // Antes que los campos: no se marcan las fases de una cotización que ya venció. «Hoy» es el de la empresa y no el de UTC.
        return await EnsureStillValidAsync(tenant, quotation, cancellationToken);
    }

    /// <summary>
    /// Lo que congela aprobar por el enlace: las fases son opcionales de esta cotización y el agregado congela el plan de pagos
    /// (<see cref="ProjectApprovalChannel.Link"/>, sin persona). Aprobar y su vista previa lo recorren por aquí, así el total que ve el
    /// cliente es el que queda; las opcionales marcadas pueden dejar un total que no cabe en la columna, y los dos dan el mismo 422
    /// (tarjeta 753). Devuelve el instante de la aprobación.
    /// </summary>
    internal static DateTimeOffset ApplyLinkApproval(
        Quotation quotation, IReadOnlyList<Guid> acceptedOptionalPhaseIds, TenantCalendar calendar)
    {
        var accepted = ProjectAcceptedPhases.EnsureOptionalOf(quotation, acceptedOptionalPhaseIds);
        quotation.ApproveProject(calendar.Today, ProjectApprovalChannel.Link, accepted, recordedBy: null, calendar.UtcNow);
        quotation.EnsureAmountsFit();
        return calendar.UtcNow;
    }

    /// <summary>La página: <c>Approved</c> si este enlace aprobó la cotización, <c>Rejected</c> si por él se rechazó, <c>Open</c> si sigue
    /// abierto, y el 409 sin motivo si no.</summary>
    public async Task<PublicProjectQuotationDto> ComposeAsync(
        ProjectPublicTenant tenant, ProjectApprovalLink link, Quotation quotation, CancellationToken cancellationToken)
    {
        var approved = link.Approved(quotation);
        var rejected = link.Rejected(quotation);
        if (!approved && !rejected && !link.IsOpenFor(quotation))
        {
            throw Closed();
        }

        await EnsureStillValidAsync(tenant, quotation, cancellationToken);
        var view = await ProjectClientViews.ComposeAsync(quotation, tenant.TenantId, customers, tenantDirectory, cancellationToken);
        var regional = await tenantDirectory.GetRegionalSettingsAsync(new TenantId(tenant.TenantId), cancellationToken)
            ?? throw ProjectPublicResolver.ApprovalNotFound();
        return new PublicProjectQuotationDto(
            tenant.Name,
            await branding.LogoUrlAsync(tenant.TenantId, cancellationToken),
            approved ? "Approved" : rejected ? "Rejected" : "Open",
            view,
            approved && quotation.ProjectApproval is { } approval
                ? new PublicProjectApprovalDto(approval.ApprovedOn, approval.AcceptedOptionalPhaseIds)
                : null,
            ProjectClientResponseDto.From(quotation.ActiveProjectClientResponse()),
            new PublicProjectRegionalFormatDto(regional.TimeZone, regional.DateFormat, regional.NumberFormat));
    }

    /// <summary>El enlace existe pero ya no está abierto (editada, reenviada, anulada, vencida o aprobada por otra vía): un solo 409 que no
    /// le cuenta al cliente lo que no le toca.</summary>
    internal static ResourceConflictException Closed() =>
        new(ProjectErrors.ApprovalClosed, "This approval link is no longer open.");
}

/// <summary>
/// La página del cliente. Además deja la marca de que la abrió (spec 796), y sólo cuando el enlace sigue abierto: una respuesta en sólo
/// lectura no registra, ni la vista previa de la consola (que no pasa por aquí). Registrar va después de armar la respuesta y nunca la
/// daña (CA-1).
/// </summary>
public sealed partial class LookupPublicProjectQuotationHandler(
    PublicProjectApprovals approvals,
    IProjectApprovalLinkRepository links,
    IClock clock,
    ILogger<LookupPublicProjectQuotationHandler> logger)
    : IQueryHandler<LookupPublicProjectQuotationQuery, PublicProjectQuotationDto>
{
    // Una base lenta no retiene la página.
    private static readonly TimeSpan RecordTimeout = TimeSpan.FromSeconds(2);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Could not record the view of approval link {LinkId}: {ExceptionType}. The client got the quotation anyway.")]
    private static partial void LogViewNotRecorded(ILogger logger, Guid linkId, string exceptionType);

    public async Task<PublicProjectQuotationDto> HandleAsync(
        LookupPublicProjectQuotationQuery query, CancellationToken cancellationToken)
    {
        var (tenant, link, quotation) =
            await approvals.FindSettledAsync(query.TenantSlug, query.Token, tracked: false, cancellationToken);
        var page = await approvals.ComposeAsync(tenant, link, quotation, cancellationToken);
        if (link.IsOpenFor(quotation))
        {
            await RecordViewAsync(tenant.TenantId, link.Id);
        }

        return page;
    }

    // Con su propio plazo y no con el token del request: cerrar la pestaña no pierde la apertura.
    private async Task RecordViewAsync(Guid tenantId, Guid linkId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(RecordTimeout);
            await links.RecordViewAsync(tenantId, linkId, clock.UtcNow, timeout.Token);
        }
        // Deliberadamente ancho y sin relanzar: la respuesta ya está armada y nada de registrar la puede dañar. Sólo el tipo: el
        // mensaje de la excepción no va al log.
        catch (Exception exception)
        {
            LogViewNotRecorded(logger, linkId, exception.GetType().Name);
        }
    }
}

/// <summary>
/// Aprobar por el enlace (spec 2026-12-15 de envío, D-5): sin sesión, el token es la llave. Orden: el enlace (404) → si este enlace ya
/// aprobó, devuelve la aprobada sin cambiar nada y aunque el cuerpo traiga otras fases (CA-4) → si no está abierto, 409 → el validador
/// → las fases son opcionales de esta cotización → «hoy» en la zona de la empresa → el agregado congela el plan de pagos
/// (<see cref="ProjectApprovalChannel.Link"/>, sin persona) → el enlace queda aprobado → historial, evento y auditoría de sistema, todo
/// en la misma transacción. Si el guardado cae por la versión (otra aprobación ganó, un comentario del cliente, una edición, una
/// anulación o la aprobación a mano), lo que escribió se va con su transacción y se decide de nuevo
/// (<see cref="PublicProjectApprovals.RetryOnCollisionAsync"/>): si ganó este mismo enlace, devuelve la aprobada; si el enlace sigue
/// abierto (se pidieron cambios), aprueba encima; si se cerró, 409. Una pública contra una manual deja una sola.
/// </summary>
public sealed class ApprovePublicProjectQuotationHandler(
    PublicProjectApprovals approvals,
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IValidator<ApprovePublicProjectQuotationCommand> validator)
    : ICommandHandler<ApprovePublicProjectQuotationCommand, PublicProjectQuotationDto>
{
    public Task<PublicProjectQuotationDto> HandleAsync(
        ApprovePublicProjectQuotationCommand command, CancellationToken cancellationToken) =>
        approvals.RetryOnCollisionAsync(
            command.TenantSlug, command.Token, () => ApproveAsync(command, cancellationToken), cancellationToken);

    private async Task<PublicProjectQuotationDto> ApproveAsync(
        ApprovePublicProjectQuotationCommand command, CancellationToken cancellationToken)
    {
        var (tenant, link, quotation) =
            await approvals.FindSettledAsync(command.TenantSlug, command.Token, tracked: true, cancellationToken);
        if (link.Approved(quotation))
        {
            return await approvals.ComposeAsync(tenant, link, quotation, cancellationToken);
        }

        var calendar = await approvals.EnsureOpenAsync(tenant, link, quotation, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var now = PublicProjectApprovals.ApplyLinkApproval(quotation, command.AcceptedOptionalPhaseIds!, calendar);
        link.MarkApproved(now);
        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Approved,
            memberId: null,
            QuotationChangeSummary.ProjectApproved(ProjectApprovalChannel.Link),
            now));
        lifecycleEvents.PublishProjectApproved(quotation, now);
        auditPublisher.PublishBySystem(tenant.TenantId, "quotation.project.approved", quotation.Id.ToString(), "success", now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await approvals.ComposeAsync(tenant, link, quotation, cancellationToken);
    }
}

/// <summary>
/// El total que quedaría al aprobar por el enlace con esa selección, sin persistir nada (tarjeta 529). Aprueba <b>en memoria</b> una
/// cotización leída sin rastreo, por el mismo paso que aprobar (<see cref="PublicProjectApprovals.ApplyLinkApproval"/>), y lee los totales
/// de la vista del cliente, así que coincide por construcción con lo que queda congelado. El orden es el de aprobar: el enlace (404) →
/// abierto y vigente (409) → el validador (422) → las fases. No se compone la página: con la cotización ya aprobada en memoria y el enlace
/// sin marcar respondería 409. Sin historial, auditoría, evento ni <c>SaveChangesAsync</c>. Un enlace que ya aprobó es 409: la página en
/// <c>Approved</c> no ofrece casillas.
/// </summary>
public sealed class PreviewPublicProjectQuotationHandler(
    PublicProjectApprovals approvals,
    IValidator<PreviewPublicProjectQuotationQuery> validator)
    : IQueryHandler<PreviewPublicProjectQuotationQuery, PublicProjectQuotationPreviewDto>
{
    public async Task<PublicProjectQuotationPreviewDto> HandleAsync(
        PreviewPublicProjectQuotationQuery query, CancellationToken cancellationToken)
    {
        // Sin rastreo: la aprobación muta el agregado en memoria y nada puede quedar en el change tracker.
        var (tenant, link, quotation) =
            await approvals.FindSettledAsync(query.TenantSlug, query.Token, tracked: false, cancellationToken);
        var calendar = await approvals.EnsureOpenAsync(tenant, link, quotation, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        PublicProjectApprovals.ApplyLinkApproval(quotation, query.AcceptedOptionalPhaseIds!, calendar);
        return new PublicProjectQuotationPreviewDto(ProjectClientView.Build(quotation, tenant.Name, customerName: null).Totals);
    }
}
