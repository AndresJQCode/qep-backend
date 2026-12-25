namespace Modules.Quotations.Domain;

/// <summary>
/// Cómo estaba la cotización antes de <see cref="Quotation.SendProject"/>: lo que <see cref="Quotation.RevertProjectSend"/> devuelve
/// cuando el proveedor rechaza el correo (spec 2026-12-15 de envío, D-4).
/// </summary>
public readonly record struct ProjectSendUndo(QuotationStatus Status, DateTimeOffset? SentAt);

/// <summary>
/// El enlace de aprobación (<c>ProjectApprovalLink</c>, spec 2026-12-15 de envío): la dirección secreta con que el cliente lee y aprueba
/// la versión de la cotización de proyecto que se le envió. Sólo guarda el SHA-256 del token (el token vive en el correo), la versión
/// de la cotización para la que se emitió y cuándo se revocó o aprobó. No es parte del agregado <see cref="Quotation"/>: emitirlo no
/// sube su versión por sí mismo.
///
/// <b>Cuándo está abierto</b> (D-2): mientras la cotización siga <see cref="QuotationStatus.Sent"/> y en la versión del enlace. Editar,
/// anular, vencer, aprobar a mano, rechazar o cualquier otro cambio sube la versión o cambia el estado, y el enlace queda cerrado sin
/// que nadie tenga que acordarse de revocarlo: hay un camino que se olvida y deja aprobar una versión que el cliente no recibió. Sólo
/// reenviar y el correo rechazado lo revocan, de forma explícita. La única respuesta que sube la versión y lo deja abierto es pedir
/// cambios, con <see cref="KeepOpenFor"/>.
/// </summary>
public sealed class ProjectApprovalLink
{
    // EF Core materializa por acá; Issue es la única entrada para el código.
    private ProjectApprovalLink()
    {
        TokenHash = [];
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public QuotationId QuotationId { get; private set; }

    /// <summary>SHA-256 del token (<c>PublicLinkTokens.HashOf</c> de BuildingBlocks.Application): el token nunca se guarda.</summary>
    public byte[] TokenHash { get; private set; }

    /// <summary>La <see cref="Quotation.Version"/> que tenía la cotización una vez enviada: la que el cliente recibió.</summary>
    public long QuotationVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Cuándo el cliente aprobó por este enlace; el enlace sigue mostrando esa aprobación en sólo lectura.</summary>
    public DateTimeOffset? ApprovedAt { get; private set; }

    /// <summary>Cuántos pedidos de cambios registró este enlace: cada uno escribe historial, evento, auditoría y campana, así que
    /// está acotado a <see cref="MaxChangeRequests"/> (spec 813). Reenviar emite un enlace nuevo que empieza en cero.</summary>
    public int ChangeRequestCount { get; private set; }

    /// <summary>La precisión con que se guarda la última apertura (spec 796): se escribe a lo sumo una vez por minuto por enlace,
    /// venga la consulta de donde venga.</summary>
    public static readonly TimeSpan ViewPrecision = TimeSpan.FromMinutes(1);

    /// <summary>La primera vez que el cliente abrió la página de este enlace, o nulo. Sin IP ni navegador: sólo el instante. Lo
    /// escribe la consulta pública en su propia sentencia, no la unidad de trabajo, y nunca sube la versión.</summary>
    public DateTimeOffset? FirstViewedAt { get; private set; }

    /// <summary>La última apertura, con la precisión de <see cref="ViewPrecision"/>.</summary>
    public DateTimeOffset? LastViewedAt { get; private set; }

    /// <summary>Este envío entra al seguimiento (spec 796, CA-3): sólo los enlaces que emite <see cref="Issue"/>. Los que ya
    /// existían al desplegar quedan fuera, así no se avisan de golpe las cotizaciones viejas.</summary>
    public bool FollowUp { get; private set; }

    /// <summary>Cuándo se avisó que el cliente no ha respondido, o nulo: el aviso sale una vez por envío.</summary>
    public DateTimeOffset? AwaitingReplyNotifiedAt { get; private set; }

    /// <summary>Cuándo se avisó que la cotización está por vencer, o nulo: el aviso sale una vez por envío.</summary>
    public DateTimeOffset? ExpiringNotifiedAt { get; private set; }

    /// <summary>El tope de pedidos de cambios de un enlace.</summary>
    public const int MaxChangeRequests = 20;

    /// <summary>Todavía cabe otro pedido de cambios. Aprobar y rechazar no lo miran.</summary>
    public bool HasRoomForChanges() => ChangeRequestCount < MaxChangeRequests;

    /// <summary>Un enlace nuevo para la versión <paramref name="quotationVersion"/> (la de después de enviar), sin revocar ni aprobar.</summary>
    public static ProjectApprovalLink Issue(
        Guid tenantId, QuotationId quotationId, byte[] tokenHash, long quotationVersion, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tokenHash);
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("An approval link needs its tenant.", nameof(tenantId));
        }

        if (tokenHash.Length == 0)
        {
            throw new ArgumentException("An approval link needs the hash of its token.", nameof(tokenHash));
        }

        return new ProjectApprovalLink
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            QuotationId = quotationId,
            TokenHash = tokenHash,
            QuotationVersion = quotationVersion,
            CreatedAt = now,
            FollowUp = true,
        };
    }

    /// <summary>Lo cierra para siempre (reenvío o correo rechazado). Idempotente: el primer instante gana y nunca se reabre.</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;

    /// <summary>El cliente aprobó por este enlace. El historial, el evento y el estado de la cotización los pone quien llama.</summary>
    public void MarkApproved(DateTimeOffset now) => ApprovedAt ??= now;

    /// <summary>
    /// El enlace abre la cotización para leerla y aprobarla: sin revocar ni aprobar, de esta misma cotización y empresa, enviada y en
    /// la versión para la que se emitió.
    /// </summary>
    public bool IsOpenFor(Quotation quotation)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        return RevokedAt is null
            && ApprovedAt is null
            && Belongs(quotation)
            && quotation.Status == QuotationStatus.Sent
            && quotation.Version == QuotationVersion;
    }

    /// <summary>Este enlace fue el que aprobó la cotización y ella sigue aprobada: la página lo muestra en sólo lectura. Cualquier otro
    /// enlace de una aprobada está cerrado.</summary>
    public bool Approved(Quotation quotation)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        return ApprovedAt is not null && Belongs(quotation) && quotation.Status == QuotationStatus.Approved;
    }

    /// <summary>
    /// El cliente pidió cambios por este enlace (spec 792, R1): la respuesta subió la versión de la cotización pero lo que recibió
    /// no cambió, así que el enlace pasa a la versión nueva, cuenta un pedido (spec 813) y sigue abierto. Sobre uno revocado,
    /// aprobado, de otra cotización, de una que ya no está enviada o sin cupo (<see cref="HasRoomForChanges"/>) lanza sin cambiar
    /// nada: quien llama lo encontró abierto y con cupo antes de registrar la respuesta.
    /// </summary>
    public void KeepOpenFor(Quotation quotation)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        if (RevokedAt is not null || ApprovedAt is not null || !Belongs(quotation) || quotation.Status != QuotationStatus.Sent)
        {
            throw new InvalidOperationException("Only an open approval link of a sent quotation can stay open.");
        }

        if (!HasRoomForChanges())
        {
            throw new InvalidOperationException("The approval link has no room for another change request.");
        }

        QuotationVersion = quotation.Version;
        ChangeRequestCount++;
    }

    /// <summary>Este enlace fue el que rechazó la cotización (spec 792, R2) y ese rechazo sigue vigente: la página lo muestra en
    /// sólo lectura. El enlace ya está cerrado porque rechazar subió la versión y no lo movió.</summary>
    public bool Rejected(Quotation quotation)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        return Belongs(quotation)
            && quotation.Status == QuotationStatus.Sent
            && quotation.ActiveProjectClientResponse() is { Answer: ProjectClientAnswer.Rejected } response
            && response.LinkId == Id;
    }

    private bool Belongs(Quotation quotation) => quotation.TenantId == TenantId && quotation.Id == QuotationId;
}
