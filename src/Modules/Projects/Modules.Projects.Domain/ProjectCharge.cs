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

/// <summary>De dónde salió la factura de un cobro (spec 2026-12-22, tarjeta 635). Se guarda por nombre, como <see cref="TimeEntrySource"/>.
/// Hoy sólo se escribe <see cref="Manual"/>; <see cref="Electronic"/> se declara para que una factura hecha desde QEP no se pueda tocar a mano
/// (<c>projects.charge.invoice_electronic</c>) cuando la rebanada de la factura electrónica la escriba.</summary>
public enum ProjectInvoiceSource
{
    Manual,
    Electronic,
}

/// <summary>En qué va un cobro. Viaja por nombre. <see cref="Draft"/> es de los borradores por horas. El ciclo de un cobro cobrable es
/// <see cref="Confirmed"/> → <see cref="Invoiced"/> → <see cref="Paid"/>, y hacia atrás de a un paso.</summary>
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
/// (<see cref="Mark"/>) y la del hito anulado sin haberlo cobrado (<see cref="BornVoided"/>), y cambia con <see cref="Void"/> y, desde la
/// tarjeta 635, con la factura escrita a mano (<see cref="SetInvoice"/>, <see cref="RemoveInvoice"/>) y el pago (<see cref="SetPayment"/>,
/// <see cref="RemovePayment"/>). Un cobro anulado no se toca más: volver a marcar el hito crea otro.
/// </summary>
public sealed class ProjectCharge
{
    public const int ConceptMaxLength = 200;

    public const int ReasonMaxLength = 500;

    /// <summary>El tope del número de factura, el de <c>Order.InvoiceNumberMaxLength</c>.</summary>
    public const int InvoiceNumberMaxLength = 40;

    /// <summary>El tope de la nota del pago, el de <c>TimeEntry.NoteMaxLength</c>.</summary>
    public const int PaymentNoteMaxLength = 500;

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

    /// <summary>El número de la factura, recortado; <c>null</c> mientras el cobro no esté facturado.</summary>
    public string? InvoiceNumber { get; private set; }

    public DateOnly? InvoiceIssuedOn { get; private set; }

    /// <summary>De dónde salió la factura; <c>null</c> sin factura. No viaja en el DTO: la pantalla decide con <c>allowedActions</c>.</summary>
    public ProjectInvoiceSource? InvoiceSource { get; private set; }

    /// <summary>El motivo de la última vez que se quitó la factura. La auditoría sólo lleva nombres de campos, así que el motivo vive acá.
    /// Queda aunque después se vuelva a facturar.</summary>
    public string? InvoiceRemovedReason { get; private set; }

    public DateTimeOffset? InvoiceRemovedAt { get; private set; }

    public DateOnly? PaidOn { get; private set; }

    /// <summary>La nota del pago, recortada; vacía queda <c>null</c>.</summary>
    public string? PaymentNote { get; private set; }

    /// <summary>La membresía de quien marcó; <c>null</c> si quien llamó no tenía una activa.</summary>
    public Guid? CreatedByMemberId { get; private set; }

    /// <summary>Token de concurrencia: nace en 1 y sube en cada cambio (anular, facturar, pagar y quitarlos).</summary>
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

    /// <summary>
    /// Escribe la factura hecha por fuera: pasa de <see cref="ProjectChargeStatus.Confirmed"/> a <see cref="ProjectChargeStatus.Invoiced"/>, con
    /// origen <see cref="ProjectInvoiceSource.Manual"/>. Sobre una factura escrita a mano la reemplaza (corregir un número mal digitado) y
    /// devuelve <c>false</c> sin tocar nada si los valores son los mismos. Uno en borrador o anulado es 422 <c>not_confirmed</c>, uno pagado,
    /// <c>paid</c>, y una factura electrónica, <c>invoice_electronic</c>. Falla antes de tocar nada.
    /// </summary>
    public bool SetInvoice(string number, DateOnly issuedOn, DateTimeOffset now)
    {
        var normalized = NormalizeInvoiceNumber(number);
        switch (Status)
        {
            case ProjectChargeStatus.Confirmed:
                break;
            case ProjectChargeStatus.Invoiced:
                EnsureManualInvoice();
                if (InvoiceNumber == normalized && InvoiceIssuedOn == issuedOn)
                {
                    return false;
                }

                break;
            case ProjectChargeStatus.Paid:
                throw PaidError("The invoice of a paid charge cannot be changed; remove the payment first.");
            default:
                throw new ProjectsDomainException(ProjectsErrorCodes.ChargeNotConfirmed, "Only a confirmed charge can be invoiced.");
        }

        Status = ProjectChargeStatus.Invoiced;
        InvoiceNumber = normalized;
        InvoiceIssuedOn = issuedOn;
        InvoiceSource = ProjectInvoiceSource.Manual;
        Touch(now);
        return true;
    }

    /// <summary>
    /// Quita la factura escrita a mano, con su motivo (recortado, que queda guardado): el cobro vuelve a <see cref="ProjectChargeStatus.Confirmed"/>
    /// y se puede anular de nuevo. Mira primero el pago: uno pagado es 422 <c>paid</c> (primero se quita el pago), también si la factura es
    /// electrónica; una electrónica sin pagar, <c>invoice_electronic</c>, y uno sin factura, <c>not_invoiced</c>. Falla antes de tocar nada.
    /// </summary>
    public void RemoveInvoice(string reason, DateTimeOffset now)
    {
        var normalized = NormalizeReason(reason);
        switch (Status)
        {
            case ProjectChargeStatus.Invoiced:
                EnsureManualInvoice();
                break;
            case ProjectChargeStatus.Paid:
                throw PaidError("The invoice of a paid charge cannot be removed; remove the payment first.");
            default:
                throw NotInvoiced();
        }

        Status = ProjectChargeStatus.Confirmed;
        InvoiceNumber = null;
        InvoiceIssuedOn = null;
        InvoiceSource = null;
        InvoiceRemovedReason = normalized;
        InvoiceRemovedAt = now;
        Touch(now);
    }

    /// <summary>
    /// Marca el pago: sólo un cobro facturado pasa a <see cref="ProjectChargeStatus.Paid"/>, también el del anticipo y también si la factura es
    /// electrónica (el pago no la toca). Sobre uno ya pagado corrige la fecha o la nota, y devuelve <c>false</c> sin tocar nada si son las mismas.
    /// El estado se mira antes que la fecha: uno sin facturar es 422 <c>not_invoiced</c>, y una fecha posterior a <paramref name="today"/> (la del
    /// tenant, no la de la máquina) es 422 <c>validation.failed</c> en <c>paidOn</c>. Falla antes de tocar nada.
    /// </summary>
    public bool SetPayment(DateOnly paidOn, string? note, DateOnly today, DateTimeOffset now)
    {
        if (Status is not (ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid))
        {
            throw NotInvoiced();
        }

        if (paidOn > today)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "The payment date is after today in the tenant time zone.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["PaidOn"] = ["La fecha del pago no puede ser posterior a hoy."] });
        }

        var normalized = NormalizePaymentNote(note);
        if (Status == ProjectChargeStatus.Paid && PaidOn == paidOn && PaymentNote == normalized)
        {
            return false;
        }

        Status = ProjectChargeStatus.Paid;
        PaidOn = paidOn;
        PaymentNote = normalized;
        Touch(now);
        return true;
    }

    /// <summary>
    /// Quita el pago: el cobro pagado vuelve a <see cref="ProjectChargeStatus.Invoiced"/> con la misma factura. Uno facturado y sin pago ya está
    /// como se pidió: devuelve <c>false</c> sin tocar nada. Uno sin facturar es 422 <c>not_invoiced</c>.
    /// </summary>
    public bool RemovePayment(DateTimeOffset now)
    {
        switch (Status)
        {
            case ProjectChargeStatus.Paid:
                break;
            case ProjectChargeStatus.Invoiced:
                return false;
            default:
                throw NotInvoiced();
        }

        Status = ProjectChargeStatus.Invoiced;
        PaidOn = null;
        PaymentNote = null;
        Touch(now);
        return true;
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }

    private void EnsureManualInvoice()
    {
        if (InvoiceSource == ProjectInvoiceSource.Electronic)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ChargeInvoiceElectronic, "An electronic invoice is not changed by hand.");
        }
    }

    private static ProjectsDomainException PaidError(string message) => new(ProjectsErrorCodes.ChargePaid, message);

    private static ProjectsDomainException NotInvoiced() =>
        new(ProjectsErrorCodes.ChargeNotInvoiced, "The charge has no invoice.");

    private static string NormalizeInvoiceNumber(string number)
    {
        var trimmed = number?.Trim();
        ArgumentException.ThrowIfNullOrEmpty(trimmed, nameof(number));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, InvoiceNumberMaxLength, nameof(number));
        return trimmed;
    }

    private static string? NormalizePaymentNote(string? note)
    {
        var trimmed = note?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, PaymentNoteMaxLength, nameof(note));
        return trimmed;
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
