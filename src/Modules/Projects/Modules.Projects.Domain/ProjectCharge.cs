namespace Modules.Projects.Domain;

/// <summary>De qué es un cobro. Viaja por nombre. Esta rebanada sólo escribe <see cref="Milestone"/> y <see cref="Support"/>; los otros dos
/// los escriben las rebanadas de lo ejecutado y de lo fuera de alcance.</summary>
public enum ProjectChargeKind
{
    Milestone,
    Support,
    Executed,
    OutOfScope,
}

/// <summary>En qué va un cobro. Viaja por nombre. <see cref="Draft"/> es de los borradores por horas, <see cref="Invoiced"/> y
/// <see cref="Paid"/> los escribe la rebanada de factura y pago: esta rebanada sólo escribe <see cref="Confirmed"/> y
/// <see cref="Voided"/>.</summary>
public enum ProjectChargeStatus
{
    Draft,
    Confirmed,
    Invoiced,
    Paid,
    Voided,
}

/// <summary>Los montos de un cobro tal como se congelaron al aprobar la cotización: la base antes de IVA, partida en gravada y exenta, y el
/// IVA. <see cref="Total"/> es <c>Base + TaxAmount</c> y no se guarda.</summary>
public sealed record ProjectChargeAmounts(decimal Base, decimal TaxableBase, decimal ExemptBase, decimal TaxAmount)
{
    public decimal Total => Base + TaxAmount;
}

/// <summary>
/// Cobro (<c>ProjectCharge</c>): lo que se le cobra al cliente de un proyecto en un momento dado (spec 2026-12-22, tarjeta 633). Vive fuera
/// del agregado <see cref="Project"/>, como <see cref="TimeEntry"/>: marcar o anular un cobro no sube la versión del proyecto, o cada
/// cobro invalidaría el <c>If-Match</c> del tablero que tienen abierto los demás. Se crea con dos fábricas, la del cobro marcado
/// (<see cref="Mark"/>) y la del hito anulado sin haberlo cobrado (<see cref="BornVoided"/>), y tiene un solo cambio, <see cref="Void"/>.
/// Un cobro anulado no se toca más: volver a marcar el hito crea otro.
/// </summary>
public sealed class ProjectCharge
{
    public const int ConceptMaxLength = 200;

    public const int ReasonMaxLength = 500;

    private ProjectCharge()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    /// <summary>El consecutivo de la empresa, sin prefijo (el contrato no define uno).</summary>
    public long Number { get; private set; }

    public ProjectChargeKind Kind { get; private set; }

    public ProjectChargeStatus Status { get; private set; }

    /// <summary>El nombre del hito congelado al marcar; en el soporte, «Soporte».</summary>
    public string Concept { get; private set; } = string.Empty;

    /// <summary>La moneda del plan: un monto sin moneda no se puede leer después.</summary>
    public string Currency { get; private set; } = string.Empty;

    public decimal Base { get; private set; }

    public decimal TaxableBase { get; private set; }

    public decimal ExemptBase { get; private set; }

    public decimal TaxAmount { get; private set; }

    /// <summary><c>Base + TaxAmount</c>: no se guarda.</summary>
    public decimal Total => Base + TaxAmount;

    /// <summary>Referencia blanda al hito congelado en la cotización; <c>null</c> en el soporte.</summary>
    public Guid? MilestoneId { get; private set; }

    public string? VoidReason { get; private set; }

    public DateTimeOffset? VoidedAt { get; private set; }

    /// <summary>La membresía de quien marcó; <c>null</c> si quien llamó no tenía una activa.</summary>
    public Guid? CreatedByMemberId { get; private set; }

    /// <summary>Token de concurrencia: nace en 1 y sube una vez al anular.</summary>
    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>El cobro de un hito o del soporte que se marca: nace <see cref="ProjectChargeStatus.Confirmed"/>, con los montos que le
    /// dan y sin motivo.</summary>
    public static ProjectCharge Mark(
        Guid tenantId,
        Guid projectId,
        long number,
        ProjectChargeKind kind,
        string concept,
        string currency,
        ProjectChargeAmounts amounts,
        Guid? milestoneId,
        Guid? createdByMemberId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        var charge = Create(tenantId, projectId, number, kind, concept, currency, amounts, milestoneId, createdByMemberId, now);
        charge.Status = ProjectChargeStatus.Confirmed;
        return charge;
    }

    /// <summary>El hito que se anula sin haberse cobrado: nace <see cref="ProjectChargeStatus.Voided"/>, con número, motivo y los montos del
    /// hito, para que quede en el historial. <see cref="VoidedAt"/> es <see cref="CreatedAt"/>.</summary>
    public static ProjectCharge BornVoided(
        Guid tenantId,
        Guid projectId,
        long number,
        string concept,
        string currency,
        ProjectChargeAmounts amounts,
        Guid milestoneId,
        Guid? createdByMemberId,
        string reason,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        var charge = Create(
            tenantId, projectId, number, ProjectChargeKind.Milestone, concept, currency, amounts, milestoneId, createdByMemberId, now);
        charge.Status = ProjectChargeStatus.Voided;
        charge.VoidReason = NormalizeReason(reason);
        charge.VoidedAt = now;
        return charge;
    }

    /// <summary>Anula el cobro con su motivo (recortado). Sólo se anula uno <see cref="ProjectChargeStatus.Confirmed"/>: uno ya anulado es 422
    /// <c>already_voided</c>, y uno facturado o pagado, 422 <c>invoiced</c> o <c>paid</c>. Falla antes de tocar nada.</summary>
    public void Void(string reason, DateTimeOffset now)
    {
        var normalized = NormalizeReason(reason);
        switch (Status)
        {
            case ProjectChargeStatus.Confirmed:
                break;
            case ProjectChargeStatus.Voided:
                throw new ProjectsDomainException(ProjectsErrorCodes.ChargeAlreadyVoided, "The charge is already voided.");
            case ProjectChargeStatus.Invoiced:
                throw new ProjectsDomainException(ProjectsErrorCodes.ChargeInvoiced, "An invoiced charge cannot be voided.");
            case ProjectChargeStatus.Paid:
                throw new ProjectsDomainException(ProjectsErrorCodes.ChargePaid, "A paid charge cannot be voided.");
            default:
                // Un cobro en borrador no se puede crear todavía: cómo se descarta lo decide la rebanada de los borradores por horas.
                throw new InvalidOperationException($"A charge in status '{Status}' cannot be voided yet.");
        }

        Status = ProjectChargeStatus.Voided;
        VoidReason = normalized;
        VoidedAt = now;
        Version++;
        UpdatedAt = now;
    }

    private static ProjectCharge Create(
        Guid tenantId,
        Guid projectId,
        long number,
        ProjectChargeKind kind,
        string concept,
        string currency,
        ProjectChargeAmounts amounts,
        Guid? milestoneId,
        Guid? createdByMemberId,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(concept);
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(concept.Length, ConceptMaxLength);
        return new ProjectCharge
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            Number = number,
            Kind = kind,
            Concept = concept,
            Currency = currency,
            Base = amounts.Base,
            TaxableBase = amounts.TaxableBase,
            ExemptBase = amounts.ExemptBase,
            TaxAmount = amounts.TaxAmount,
            MilestoneId = milestoneId,
            CreatedByMemberId = createdByMemberId,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    private static string NormalizeReason(string reason)
    {
        var trimmed = reason?.Trim();
        ArgumentException.ThrowIfNullOrEmpty(trimmed, nameof(reason));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, ReasonMaxLength, nameof(reason));
        return trimmed;
    }
}
