namespace Modules.Projects.Domain;

/// <summary>De qué es un cobro. Viaja por nombre. <see cref="Milestone"/> y <see cref="Support"/> se marcan; <see cref="Executed"/> y
/// <see cref="OutOfScope"/> (tarjeta 668) nacen de un borrador que reclama horas (<see cref="ProjectCharge.IsByHours"/>).</summary>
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

/// <summary>Lo que se escribe en un cobro al facturarlo o corregir su factura (tarjeta 818), en el orden en que va a la auditoría.</summary>
public enum ProjectInvoiceField
{
    Status,
    Number,
    IssuedOn,
    Source,
    InvoicedResponsible,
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

/// <summary>La empresa que factura un cobro por horas, tal como se congela al confirmarlo (tarjeta 651).</summary>
public sealed record ProjectChargeIssuer(Guid CompanyId, string Name, bool ChargesVat);

/// <summary>
/// Cobro (<c>ProjectCharge</c>): lo que se le cobra al cliente de un proyecto en un momento dado (spec 2026-12-22, tarjeta 633). Vive fuera
/// del agregado <see cref="Project"/>, como <see cref="TimeEntry"/>: marcar o anular un cobro no sube la versión del proyecto, o cada
/// cobro invalidaría el <c>If-Match</c> del tablero que tienen abierto los demás. Se crea con tres fábricas, la del cobro marcado
/// (<see cref="Mark"/>), la del hito anulado sin haberlo cobrado (<see cref="BornVoided"/>) y la del borrador por horas
/// (<see cref="StartDraft"/>), y cambia con <see cref="Void"/> y, desde la
/// tarjeta 635, con la factura escrita a mano (<see cref="SetInvoice"/>, <see cref="RemoveInvoice"/>) y el pago (<see cref="SetPayment"/>,
/// <see cref="RemovePayment"/>). El borrador, además, se edita con <see cref="ExcludeEntries"/> y se confirma con <see cref="Confirm"/>
/// (tarjeta 651). Un cobro anulado no se toca más: volver a marcar el hito crea otro.
/// </summary>
public sealed class ProjectCharge
{
    public const int ConceptMaxLength = 200;

    public const int ReasonMaxLength = 500;

    /// <summary>El tope de la nota para el cliente (tarjeta 668).</summary>
    public const int ClientNoteMaxLength = 500;

    /// <summary>El tope del número de factura, el de <c>Order.InvoiceNumberMaxLength</c>.</summary>
    public const int InvoiceNumberMaxLength = 40;

    /// <summary>El tope de la nota del pago, el de <c>TimeEntry.NoteMaxLength</c>.</summary>
    public const int PaymentNoteMaxLength = 500;

    /// <summary>El tope del nombre de la empresa congelada: el de <c>Company.NameMaxLength</c>.</summary>
    public const int BillingCompanyNameMaxLength = 160;

    /// <summary>Lo que escribe facturar un cobro confirmado, a mano o con la factura electrónica.</summary>
    public static IReadOnlyList<ProjectInvoiceField> InvoicedFields { get; } =
    [
        ProjectInvoiceField.Status,
        ProjectInvoiceField.Number,
        ProjectInvoiceField.IssuedOn,
        ProjectInvoiceField.Source,
        ProjectInvoiceField.InvoicedResponsible,
    ];

    private readonly List<ProjectPreInvoice> _preInvoices = [];
    private List<Guid> _excludedEntryIds = [];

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

    /// <summary>La base de cada tasa gravada de un hito, copiada del plan al marcarlo (tarjeta 731): con ella la factura de un hito que junta tres o
    /// más tasas cuadra. <c>null</c> en un cobro por horas, en el soporte, en un hito agregado, en uno que nace anulado y en los que se marcaron o
    /// aprobaron antes: no se rellenan.</summary>
    public IReadOnlyList<ProjectTaxedBase>? TaxedBases { get; private set; }

    /// <summary>Lo que este cobro por horas descontó del anticipo, antes de IVA, congelado al confirmar (tarjeta 655): <see cref="Base"/> ya viene
    /// descontada. 0 en los demás cobros y en un borrador, que lo calcula al leer. Un anulado lo conserva como historial y deja de contar.</summary>
    public decimal AdvanceApplied { get; private set; }

    /// <summary>El cobro del anticipo del que salió <see cref="AdvanceApplied"/>; <c>null</c> si no descontó nada. Referencia blanda.</summary>
    public Guid? AdvanceChargeId { get; private set; }

    /// <summary>El período de las horas de un cobro por lo ejecutado (tarjeta 650); <c>null</c> en hitos y soporte.</summary>
    public DateOnly? PeriodFrom { get; private set; }

    public DateOnly? PeriodTo { get; private set; }

    /// <summary>Las horas que la persona desmarcó del borrador (tarjeta 651): salen en él pero no suman. Vacía en todo lo que no es un borrador.</summary>
    public IReadOnlyList<Guid> ExcludedEntryIds => _excludedEntryIds;

    /// <summary>La empresa que factura y su «cobra IVA», congelados al confirmar un cobro por horas; <c>null</c> en los demás.</summary>
    public Guid? BillingCompanyId { get; private set; }

    public string? BillingCompanyName { get; private set; }

    public bool? BillingChargesVat { get; private set; }

    /// <summary>Las fases tal como iban al confirmar (tarjeta 651): una foto que no se consulta por campo. <c>null</c> en los demás cobros.</summary>
    public IReadOnlyList<ChargeDraftPhase>? Phases { get; private set; }

    /// <summary>Referencia blanda al hito congelado en la cotización; <c>null</c> en el soporte.</summary>
    public Guid? MilestoneId { get; private set; }

    /// <summary>La orden de compra del cliente que cubre el cobro (tarjeta 664): una como máximo, por construcción. Referencia blanda, como
    /// <see cref="AdvanceChargeId"/>: una orden no se borra. Puede quedar apuntando a una anulada en un cobro facturado.</summary>
    public Guid? PurchaseOrderId { get; private set; }

    public string? VoidReason { get; private set; }

    /// <summary>La nota para el cliente (tarjeta 668): se escribe en el borrador y queda congelada al confirmar. Sale en la página y en el
    /// correo de la prefactura, no en el PDF. <c>null</c> sin nota.</summary>
    public string? ClientNote { get; private set; }

    public DateTimeOffset? VoidedAt { get; private set; }

    /// <summary>El número de la factura, recortado; <c>null</c> mientras el cobro no esté facturado.</summary>
    public string? InvoiceNumber { get; private set; }

    public DateOnly? InvoiceIssuedOn { get; private set; }

    /// <summary>De dónde salió la factura; <c>null</c> sin factura. No viaja en el DTO: la pantalla decide con <c>allowedActions</c>.</summary>
    public ProjectInvoiceSource? InvoiceSource { get; private set; }

    /// <summary>La membresía del responsable del proyecto cuando el cobro quedó facturado (tarjeta 817): a él le cuenta la venta el informe.
    /// <c>null</c> sin factura, y en uno facturado por un pod viejo durante el despliegue.</summary>
    public Guid? InvoicedResponsibleMemberId { get; private set; }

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

    /// <summary>Todas las prefacturas que ha tenido, también las finales (tarjeta 658).</summary>
    public IReadOnlyList<ProjectPreInvoice> PreInvoices => _preInvoices;

    /// <summary>La de número mayor, también si es final; <c>null</c> si nunca tuvo. Es la que el cobro muestra.</summary>
    public ProjectPreInvoice? LatestPreInvoice => _preInvoices.MaxBy(preInvoice => preInvoice.Number);

    private ProjectPreInvoice? LivePreInvoice => _preInvoices.SingleOrDefault(preInvoice => preInvoice.IsLive);

    // Lo que el cobro permite (tarjeta 687). Una sola regla por acción: la leen los métodos de abajo para decidir si pasan y el composer para
    // ofrecer la acción a la pantalla. El estado sólo se vuelve a mirar para elegir qué error dar. No se guardan: <c>ProjectsDbContext</c> las ignora.

    /// <summary>Un cobro por horas: nace de un borrador que reclama horas, por lo ejecutado o por lo fuera del alcance.</summary>
    public bool IsByHours => IsByHoursKind(Kind);

    /// <summary>La regla de <see cref="IsByHours"/> para quien sólo tiene el tipo.</summary>
    public static bool IsByHoursKind(ProjectChargeKind kind) =>
        kind is ProjectChargeKind.Executed or ProjectChargeKind.OutOfScope;

    /// <summary>Si el cobro pide que el cliente acepte su prefactura para facturarlo: la opción de los ajustes (<paramref name="enabled"/>), y
    /// siempre en uno de lo fuera del alcance (tarjeta 668). El único sitio de esa regla.</summary>
    public bool RequiresPreInvoice(bool enabled) => enabled || Kind == ProjectChargeKind.OutOfScope;

    /// <summary>Un borrador abierto: a lo sumo uno por proyecto (<c>IX_project_charges_open_draft</c>).</summary>
    public bool IsOpenDraft => Status == ProjectChargeStatus.Draft;

    /// <summary>Desmarcar horas: sólo un borrador.</summary>
    public bool CanEditLines => IsOpenDraft;

    /// <summary>Confirmar: sólo un borrador. Que tenga líneas incluidas lo mira <see cref="Confirm"/>, que es quien las recibe.</summary>
    public bool CanConfirm => IsOpenDraft;

    /// <summary>Borrar: sólo un borrador.</summary>
    public bool CanDelete => IsOpenDraft;

    /// <summary>Anular: sólo un cobro <see cref="ProjectChargeStatus.Confirmed"/> y sin una factura electrónica vigente en
    /// <paramref name="gate"/> (tarjeta 677): la factura ya existe o puede existir afuera.</summary>
    public bool CanVoid(ProjectInvoiceGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return Status == ProjectChargeStatus.Confirmed && !HasLiveElectronicInvoice(gate);
    }

    private bool HasLiveElectronicInvoice(ProjectInvoiceGate gate) => gate.LiveElectronicInvoices.Contains(Id);

    /// <summary>La única regla de facturar, con todo lo que la impide (tarjeta 676): los códigos, en el orden en que la pantalla los muestra.
    /// Un cobro que no está <see cref="ProjectChargeStatus.Confirmed"/> da uno solo, porque no le falta un dato: no es el momento. Uno
    /// confirmado, según <paramref name="gate"/> (lo que el proyecto exige, que el agregado no conoce), la factura electrónica vigente
    /// (tarjeta 677), la prefactura sin aceptar (tarjeta 658) y la orden de compra vigente que falta (tarjeta 664), juntas. Vacía si se puede
    /// facturar.</summary>
    public IReadOnlyList<string> InvoiceBlockers(ProjectInvoiceGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        if (Status != ProjectChargeStatus.Confirmed)
        {
            return
            [
                Status switch
                {
                    ProjectChargeStatus.Invoiced => ProjectsErrorCodes.ChargeInvoiced,
                    ProjectChargeStatus.Paid => ProjectsErrorCodes.ChargePaid,
                    _ => ProjectsErrorCodes.ChargeNotConfirmed,
                },
            ];
        }

        var blockers = new List<string>();
        if (HasLiveElectronicInvoice(gate))
        {
            blockers.Add(ProjectsErrorCodes.ChargeInvoiceElectronic);
        }

        if (!HasAcceptedPreInvoiceIfRequired(gate))
        {
            blockers.Add(ProjectsErrorCodes.ChargePreInvoiceNotAccepted);
        }

        if (!HasPurchaseOrderIfRequired(gate))
        {
            blockers.Add(ProjectsErrorCodes.ChargePurchaseOrderRequired);
        }

        return blockers;
    }

    /// <summary>Se puede facturar: <see cref="InvoiceBlockers"/> está vacía.</summary>
    public bool CanInvoice(ProjectInvoiceGate gate) => InvoiceBlockers(gate).Count == 0;

    private bool HasAcceptedPreInvoiceIfRequired(ProjectInvoiceGate gate) =>
        !RequiresPreInvoice(gate.PreInvoiceRequired) || LivePreInvoice is { Status: ProjectPreInvoiceStatus.Accepted };

    private bool HasPurchaseOrderIfRequired(ProjectInvoiceGate gate) =>
        !gate.PurchaseOrderRequired || (PurchaseOrderId is { } order && gate.PurchaseOrdersInForce.Contains(order));

    /// <summary>Poner, cambiar o quitar la orden (tarjeta 664): un borrador o un confirmado, siempre; uno facturado o pagado, sólo si no tiene una
    /// vigente (<paramref name="currentInForce"/>: la orden llegó después, o se anuló y la reemplaza otra); uno anulado, nunca.</summary>
    public bool CanSetPurchaseOrder(bool currentInForce) => Status switch
    {
        ProjectChargeStatus.Draft or ProjectChargeStatus.Confirmed => true,
        ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid => !currentInForce,
        _ => false,
    };

    /// <summary>Deja la orden del cobro en <paramref name="purchaseOrderId"/> (<c>null</c> la quita). La misma devuelve <c>false</c> sin tocar
    /// nada. Uno anulado es 422 <c>already_voided</c>; uno facturado o pagado con una vigente, <c>invoiced</c> o <c>paid</c>.</summary>
    public bool SetPurchaseOrder(Guid? purchaseOrderId, bool currentInForce, DateTimeOffset now)
    {
        if (Status == ProjectChargeStatus.Voided)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.ChargeAlreadyVoided, "The charge is already voided.");
        }

        if (PurchaseOrderId == purchaseOrderId)
        {
            return false;
        }

        if (!CanSetPurchaseOrder(currentInForce))
        {
            throw Status == ProjectChargeStatus.Paid
                ? PaidError("A paid charge keeps its purchase order.")
                : new ProjectsDomainException(ProjectsErrorCodes.ChargeInvoiced, "An invoiced charge keeps its purchase order.");
        }

        PurchaseOrderId = purchaseOrderId;
        Touch(now);
        return true;
    }

    /// <summary>Corregir la factura: una facturada a mano. Una pagada no se toca hasta quitar el pago, ni una electrónica.</summary>
    public bool CanEditInvoice => Status == ProjectChargeStatus.Invoiced && InvoiceSource != ProjectInvoiceSource.Electronic;

    /// <summary>Quitar la factura: las mismas condiciones que corregirla.</summary>
    public bool CanRemoveInvoice => CanEditInvoice;

    /// <summary>Marcar el pago: sólo un cobro <see cref="ProjectChargeStatus.Invoiced"/>, también si la factura es electrónica.</summary>
    public bool CanMarkPaid => Status == ProjectChargeStatus.Invoiced;

    /// <summary>Corregir el pago: sólo un cobro <see cref="ProjectChargeStatus.Paid"/>.</summary>
    public bool CanEditPayment => Status == ProjectChargeStatus.Paid;

    /// <summary>Quitar el pago: hay un pago que quitar. Uno facturado y sin pago también se acepta, sin cambios, pero la acción no se ofrece.</summary>
    public bool CanRemovePayment => CanEditPayment;

    /// <summary>Generar una prefactura: un cobro confirmado que la pide (<see cref="RequiresPreInvoice"/>) y sin una vigente. <paramref name="preInvoiceRequired"/> es la
    /// opción de los ajustes, que el agregado no conoce.</summary>
    public bool CanGeneratePreInvoice(bool preInvoiceRequired) =>
        Status == ProjectChargeStatus.Confirmed && RequiresPreInvoice(preInvoiceRequired) && LivePreInvoice is null;

    /// <summary>Responder: un cobro confirmado con una prefactura abierta.</summary>
    public bool CanRespondPreInvoice => Status == ProjectChargeStatus.Confirmed && LivePreInvoice is { IsOpen: true };

    /// <summary>Anular la prefactura: un cobro confirmado con una vigente, también aceptada. La aceptada no se anula con una factura electrónica
    /// vigente en <paramref name="gate"/>, porque es la que respalda esa factura (tarjeta 740).</summary>
    public bool CanVoidPreInvoice(ProjectInvoiceGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return HasPreInvoiceToVoid
            && !(LivePreInvoice is { Status: ProjectPreInvoiceStatus.Accepted } && HasLiveElectronicInvoice(gate));
    }

    private bool HasPreInvoiceToVoid => Status == ProjectChargeStatus.Confirmed && LivePreInvoice is not null;

    /// <summary>Enviar o reenviar la prefactura: una que se puede responder y tiene cuenta a la que transferir (tarjeta 659).</summary>
    public bool CanSendPreInvoice => CanRespondPreInvoice && LatestPreInvoice?.BillingAccount is not null;

    /// <summary>Volver a marcar el hito o el soporte: sólo un cobro anulado, y sólo si es el más reciente de lo suyo (eso lo decide el composer,
    /// que ve los demás cobros).</summary>
    public bool CanChargeAgain => Status == ProjectChargeStatus.Voided;

    /// <summary>Nació anulado (<see cref="BornVoided"/>: <see cref="VoidedAt"/> es <see cref="CreatedAt"/>): el hito se anuló sin haberse
    /// cobrado.</summary>
    public bool WasBornVoided => VoidedAt == CreatedAt;

    /// <summary>Un hecho (entregar la fase o cerrar el proyecto) vuelve a cobrar un hito cuyo cobro se marcó y después se anuló (tarjetas 802 y
    /// 804), pero no uno que <see cref="WasBornVoided"/>: alguien decidió no cobrarlo.</summary>
    public bool CanChargeOnDelivery => CanChargeAgain && !WasBornVoided;

    /// <summary>Si un hecho cobra un hito cuyo último cobro es <paramref name="latest"/>: sin cobro, o con uno que
    /// <see cref="CanChargeOnDelivery"/>.</summary>
    public static bool IsChargedOnEvent(ProjectCharge? latest) => latest is null || latest.CanChargeOnDelivery;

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
        DateTimeOffset now,
        IReadOnlyList<ProjectTaxedBase>? taxedBases = null)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        var charge = Create(tenantId, projectId, number, kind, concept, currency, amounts, milestoneId, createdByMemberId, now);
        charge.Status = ProjectChargeStatus.Confirmed;
        charge.TaxedBases = taxedBases;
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

    /// <summary>El borrador de cobro por horas (tarjeta 650): <see cref="ProjectChargeKind.Executed"/> en <see cref="ProjectChargeStatus.Draft"/>,
    /// con su período y sin montos: se calculan al leer, y la rebanada de confirmar los escribe.</summary>
    public static ProjectCharge StartDraft(
        Guid tenantId,
        Guid projectId,
        long number,
        string concept,
        string currency,
        DateOnly periodFrom,
        DateOnly periodTo,
        Guid? createdByMemberId,
        DateTimeOffset now)
    {
        var charge = NewDraft(tenantId, projectId, number, ProjectChargeKind.Executed, concept, currency, createdByMemberId, now);
        charge.PeriodFrom = periodFrom;
        charge.PeriodTo = periodTo;
        return charge;
    }

    private static ProjectCharge NewDraft(
        Guid tenantId,
        Guid projectId,
        long number,
        ProjectChargeKind kind,
        string concept,
        string currency,
        Guid? createdByMemberId,
        DateTimeOffset now)
    {
        var charge = Create(
            tenantId, projectId, number, kind, concept, currency, new ProjectChargeAmounts(0m, 0m, 0m, 0m), null, createdByMemberId, now);
        charge.Status = ProjectChargeStatus.Draft;
        return charge;
    }

    /// <summary>El borrador de lo hecho fuera del alcance (tarjeta 668): sin período, porque trae todas las horas pendientes, y sin montos.</summary>
    public static ProjectCharge StartOutOfScopeDraft(
        Guid tenantId,
        Guid projectId,
        long number,
        string concept,
        string currency,
        Guid? createdByMemberId,
        DateTimeOffset now) =>
        NewDraft(tenantId, projectId, number, ProjectChargeKind.OutOfScope, concept, currency, createdByMemberId, now);

    /// <summary>La nota para el cliente, recortada; vacía o en blanco la borra. Sólo un borrador (422 <c>not_draft</c>). La misma nota devuelve
    /// <c>false</c> sin tocar nada.</summary>
    public bool SetClientNote(string? note, DateTimeOffset now)
    {
        if (!CanEditLines)
        {
            throw NotDraft();
        }

        var trimmed = note?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            trimmed = null;
        }
        else
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, ClientNoteMaxLength, nameof(note));
        }

        if (ClientNote == trimmed)
        {
            return false;
        }

        ClientNote = trimmed;
        Touch(now);
        return true;
    }

    /// <summary>Un cobro que no es borrador es 422 <c>not_draft</c>.</summary>
    public void EnsureDraft()
    {
        if (!IsOpenDraft)
        {
            throw NotDraft();
        }
    }

    private static ProjectsDomainException NotDraft() =>
        new(ProjectsErrorCodes.ChargeNotDraft, "Only a draft charge can be changed.");

    /// <summary>Reemplaza la lista completa de horas desmarcadas (tarjeta 651). La misma lista, sin importar el orden ni los repetidos,
    /// devuelve <c>false</c> sin tocar nada. Que cada id sea del borrador lo comprueba quien llama, que ve las horas.</summary>
    public bool ExcludeEntries(IReadOnlyCollection<Guid> entryIds, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        if (!CanEditLines)
        {
            throw NotDraft();
        }

        var next = entryIds.Distinct().ToList();
        if (next.Count == _excludedEntryIds.Count && next.ToHashSet().SetEquals(_excludedEntryIds))
        {
            return false;
        }

        _excludedEntryIds = next;
        Touch(now);
        return true;
    }

    /// <summary>
    /// Confirma el borrador (tarjeta 651): escribe los montos, la empresa y las fases de <paramref name="draft"/>, pasa a
    /// <see cref="ProjectChargeStatus.Confirmed"/>, vacía las desmarcadas y devuelve las líneas congeladas de las incluidas. Sin ninguna línea
    /// incluida es 422 <c>empty</c>. Pasar el estimado de una fase no lo frena. Falla antes de tocar nada. Lo descontado del anticipo (tarjeta
    /// 655) se congela con <paramref name="advanceChargeId"/>, que es obligatorio si el borrador descuenta algo.
    /// </summary>
    public IReadOnlyList<ProjectChargeLine> Confirm(
        ProjectChargeDraft draft, ProjectChargeIssuer issuer, Guid? advanceChargeId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(issuer);
        if (!CanConfirm)
        {
            throw NotDraft();
        }

        var lines = draft.Lines.Where(line => line.Included).Select(line => ProjectChargeLine.From(this, line)).ToList();
        if (lines.Count == 0)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.ChargeEmpty, "A draft without included lines cannot be confirmed.");
        }

        if (draft.AdvanceApplied > 0m && advanceChargeId is null)
        {
            throw new ArgumentException("A discounted draft needs the advance charge it comes from.", nameof(advanceChargeId));
        }

        Status = ProjectChargeStatus.Confirmed;
        Base = draft.Amounts.Base;
        TaxableBase = draft.Amounts.TaxableBase;
        ExemptBase = draft.Amounts.ExemptBase;
        TaxAmount = draft.Amounts.TaxAmount;
        AdvanceApplied = draft.AdvanceApplied;
        AdvanceChargeId = draft.AdvanceApplied > 0m ? advanceChargeId : null;
        BillingCompanyId = issuer.CompanyId;
        BillingCompanyName = issuer.Name;
        BillingChargesVat = issuer.ChargesVat;
        Phases = draft.Phases;
        _excludedEntryIds = [];
        Touch(now);
        return lines;
    }

    /// <summary>Anula el cobro con su motivo (recortado). Sólo se anula uno <see cref="ProjectChargeStatus.Confirmed"/>: uno ya anulado es 422
    /// <c>already_voided</c>, uno facturado o pagado, 422 <c>invoiced</c> o <c>paid</c>, y uno con factura electrónica vigente en
    /// <paramref name="gate"/>, 422 <c>invoice_electronic</c>. Falla antes de tocar nada.</summary>
    public void Void(string reason, ProjectInvoiceGate gate, DateTimeOffset now)
    {
        var normalized = NormalizeReason(reason);
        if (!CanVoid(gate))
        {
            throw VoidNotAllowed();
        }

        Status = ProjectChargeStatus.Voided;
        VoidReason = normalized;
        VoidedAt = now;
        LivePreInvoice?.Void(normalized, now);
        Touch(now);
    }

    /// <summary>
    /// Genera la prefactura con el número dado y congela la cuenta de <paramref name="payee"/> (tarjeta 658). Primero el estado del cobro
    /// (<c>not_confirmed</c>, <c>invoiced</c> o <c>paid</c>), después la opción (<c>pre_invoice.not_enabled</c>) y por último que no haya una
    /// vigente (<c>pre_invoice.already_generated</c>). Falla antes de tocar nada.
    /// </summary>
    public ProjectPreInvoice GeneratePreInvoice(long number, ProjectBillingPayee payee, bool preInvoiceRequired, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(payee);
        if (!CanGeneratePreInvoice(preInvoiceRequired))
        {
            throw GeneratePreInvoiceNotAllowed(preInvoiceRequired);
        }

        var preInvoice = ProjectPreInvoice.Create(TenantId, Id, number, AccountOf(payee), now);
        _preInvoices.Add(preInvoice);
        Touch(now);
        return preInvoice;
    }

    /// <summary>Registra la respuesta de la prefactura abierta. Sin una abierta, o con el cobro ya cerrado, es 422
    /// <c>pre_invoice.closed</c>.</summary>
    public void RespondPreInvoice(
        ProjectPreInvoiceAnswer answer, string? comment, ProjectPreInvoiceResponder responder, DateTimeOffset now)
    {
        if (!CanRespondPreInvoice)
        {
            throw PreInvoiceClosed();
        }

        LivePreInvoice!.Respond(answer, comment, responder, now);
        Touch(now);
    }

    /// <summary>Anula a mano la prefactura vigente, con su motivo (recortado). Sin una vigente, o con el cobro ya cerrado, es 422
    /// <c>pre_invoice.closed</c>, y la aceptada de un cobro con factura electrónica vigente en <paramref name="gate"/>, 422
    /// <c>invoice_electronic</c>. Falla antes de tocar nada.</summary>
    public void VoidPreInvoice(string reason, ProjectInvoiceGate gate, DateTimeOffset now)
    {
        var normalized = NormalizeReason(reason);
        if (!CanVoidPreInvoice(gate))
        {
            throw HasPreInvoiceToVoid ? ElectronicInvoiceError() : PreInvoiceClosed();
        }

        LivePreInvoice!.Void(normalized, now);
        Touch(now);
    }

    /// <summary>Pone la cuenta en la prefactura sin responder que no la tenía, si <paramref name="payee"/> la trae y es de quien factura este
    /// cobro. Devuelve <c>false</c> sin tocar nada en cualquier otro caso: una prefactura numerada no cambia de cuenta.</summary>
    public bool CompletePreInvoiceAccount(ProjectBillingPayee payee, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(payee);
        if (!CanRespondPreInvoice
            || LivePreInvoice is not { Status: ProjectPreInvoiceStatus.Generated, BillingAccount: null } preInvoice
            || AccountOf(payee) is not { } account)
        {
            return false;
        }

        preInvoice.CompleteAccount(account);
        Touch(now);
        return true;
    }

    /// <summary>Sin una prefactura abierta es 422 <c>pre_invoice.closed</c>; sin cuenta, <c>pre_invoice.billing_account_required</c>.</summary>
    public void EnsurePreInvoiceSendable()
    {
        if (!CanRespondPreInvoice)
        {
            throw PreInvoiceClosed();
        }

        if (!CanSendPreInvoice)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.PreInvoiceBillingAccountRequired, "The pre-invoice has no account to transfer to.");
        }
    }

    /// <summary>Hay un correo de la prefactura saliendo.</summary>
    public bool IsPreInvoiceBeingSent(DateTimeOffset now) => LatestPreInvoice?.IsBeingSent(now) ?? false;

    /// <summary>El enlace de un envío está abierto si la prefactura se puede responder y ese envío es el último: reenviar, responder, anular y
    /// facturar lo cierran sin tocar su fila.</summary>
    public bool IsPreInvoiceLinkOpen(Guid linkId) => CanRespondPreInvoice && LatestPreInvoice!.SendId == linkId;

    /// <summary>La única regla de qué hace la página pública con el enlace del envío <paramref name="linkId"/> (tarjeta 662): qué es 404, qué
    /// es 409 y qué se lee.</summary>
    public ProjectPreInvoiceLinkState PreInvoiceLinkStateOf(Guid linkId)
    {
        if (SentWith(linkId) is not { } preInvoice)
        {
            return ProjectPreInvoiceLinkState.Replaced;
        }

        if (IsPreInvoiceLinkOpen(linkId))
        {
            return ProjectPreInvoiceLinkState.Open;
        }

        var answeredByTheCustomer = preInvoice == LatestPreInvoice
            && preInvoice.Status is ProjectPreInvoiceStatus.Accepted or ProjectPreInvoiceStatus.ChangesRequested
            && preInvoice.RespondedBy == ProjectPreInvoiceResponder.Client
            && Status != ProjectChargeStatus.Voided;
        return answeredByTheCustomer ? ProjectPreInvoiceLinkState.Answered : ProjectPreInvoiceLinkState.Closed;
    }

    /// <summary>Marca el envío antes de que salga el correo: <c>Sent</c>, la fecha, el id del envío y el reclamo. Vale igual para reenviar.
    /// Devuelve lo que había, para <see cref="UndoPreInvoiceSend"/>.</summary>
    public ProjectPreInvoiceSend SendPreInvoice(Guid sendId, DateTimeOffset now)
    {
        EnsurePreInvoiceSendable();
        var send = LatestPreInvoice!.Send(sendId, now);
        Touch(now);
        return send;
    }

    /// <summary>El correo salió: suelta el reclamo. <c>false</c>, sin tocar nada, si ya no es el último envío de ninguna.</summary>
    public bool FinishPreInvoiceSend(Guid sendId, DateTimeOffset now)
    {
        if (SentWith(sendId) is not { } preInvoice)
        {
            return false;
        }

        preInvoice.FinishSend();
        Touch(now);
        return true;
    }

    /// <summary>El correo no salió: deshace el envío en la prefactura que lo lleva, que puede no ser la última. <c>false</c>, sin tocar nada,
    /// si nadie lo lleva.</summary>
    public bool UndoPreInvoiceSend(ProjectPreInvoiceSend send, DateTimeOffset now)
    {
        if (SentWith(send.Id) is not { } preInvoice)
        {
            return false;
        }

        preInvoice.UndoSend(send);
        Touch(now);
        return true;
    }

    private ProjectPreInvoice? SentWith(Guid sendId) => _preInvoices.SingleOrDefault(preInvoice => preInvoice.SendId == sendId);

    /// <summary>
    /// Escribe la factura hecha por fuera: pasa de <see cref="ProjectChargeStatus.Confirmed"/> a <see cref="ProjectChargeStatus.Invoiced"/>, con
    /// origen <see cref="ProjectInvoiceSource.Manual"/>. Sobre una factura escrita a mano la reemplaza (corregir un número mal digitado).
    /// Devuelve lo que cambió: al facturar, <see cref="InvoicedFields"/>; al corregir, el número normalizado, la fecha o los dos; con los
    /// mismos valores, una lista vacía y no toca nada. Uno en borrador o anulado es 422 <c>not_confirmed</c>, uno pagado,
    /// <c>paid</c>, y una factura electrónica, <c>invoice_electronic</c>. Por último, según <paramref name="gate"/>: sin prefactura aceptada es
    /// <c>pre_invoice_not_accepted</c> y después, sin orden vigente, <c>purchase_order_required</c> (tarjeta 664). Corregir una factura no mira ni
    /// la prefactura ni la orden. Falla antes de tocar nada. <paramref name="responsibleMemberId"/> (tarjeta 817) sólo se guarda al facturar un
    /// cobro confirmado: corregir la factura no cambia a quién se le cuenta la venta, tampoco si quedó sin responsable.
    /// </summary>
    public IReadOnlyList<ProjectInvoiceField> SetInvoice(string number, DateOnly issuedOn, Guid responsibleMemberId, ProjectInvoiceGate gate, DateTimeOffset now)
    {
        EnsureResponsible(responsibleMemberId);
        var normalized = NormalizeInvoiceNumber(number);
        if (!CanInvoice(gate) && !CanEditInvoice)
        {
            if (Status == ProjectChargeStatus.Confirmed)
            {
                throw FirstBlockerError(gate);
            }

            throw InvoiceChangeNotAllowed(
                "The invoice of a paid charge cannot be changed; remove the payment first.",
                new ProjectsDomainException(ProjectsErrorCodes.ChargeNotConfirmed, "Only a confirmed charge can be invoiced."));
        }

        var changed = Status == ProjectChargeStatus.Confirmed ? InvoicedFields : CorrectedInvoiceFields(normalized, issuedOn);
        if (changed.Count == 0)
        {
            return changed;
        }

        if (Status == ProjectChargeStatus.Confirmed)
        {
            InvoicedResponsibleMemberId = responsibleMemberId;
        }

        Status = ProjectChargeStatus.Invoiced;
        InvoiceNumber = normalized;
        InvoiceIssuedOn = issuedOn;
        InvoiceSource = ProjectInvoiceSource.Manual;
        Touch(now);
        return changed;
    }

    private List<ProjectInvoiceField> CorrectedInvoiceFields(string normalizedNumber, DateOnly issuedOn)
    {
        List<ProjectInvoiceField> changed = [];
        if (InvoiceNumber != normalizedNumber)
        {
            changed.Add(ProjectInvoiceField.Number);
        }

        if (InvoiceIssuedOn != issuedOn)
        {
            changed.Add(ProjectInvoiceField.IssuedOn);
        }

        return changed;
    }

    /// <summary>
    /// Marca el cobro con la factura electrónica que ya existe en el proveedor (tarjeta 677): <see cref="ProjectChargeStatus.Confirmed"/> →
    /// <see cref="ProjectChargeStatus.Invoiced"/> con origen <see cref="ProjectInvoiceSource.Electronic"/>. No mira el gate: la factura ya
    /// existe, y negar la marca la dejaría escondida. El mismo número y origen, también ya pagado, devuelve <c>false</c> sin tocar nada. En
    /// otro estado, los códigos de siempre (<c>not_confirmed</c>, <c>invoiced</c>, <c>paid</c>). Al marcar guarda
    /// <paramref name="responsibleMemberId"/> (tarjeta 817).
    /// </summary>
    public bool MarkInvoicedElectronically(string number, DateOnly issuedOn, Guid responsibleMemberId, DateTimeOffset now)
    {
        EnsureResponsible(responsibleMemberId);
        var normalized = NormalizeInvoiceNumber(number);
        if (CarriesElectronicInvoice(normalized))
        {
            return false;
        }

        if (Status != ProjectChargeStatus.Confirmed)
        {
            throw Status switch
            {
                ProjectChargeStatus.Invoiced => new ProjectsDomainException(ProjectsErrorCodes.ChargeInvoiced, "The charge is already invoiced."),
                ProjectChargeStatus.Paid => PaidError("A paid charge gets no other invoice."),
                _ => new ProjectsDomainException(ProjectsErrorCodes.ChargeNotConfirmed, "Only a confirmed charge can be invoiced."),
            };
        }

        Status = ProjectChargeStatus.Invoiced;
        InvoiceNumber = normalized;
        InvoiceIssuedOn = issuedOn;
        InvoiceSource = ProjectInvoiceSource.Electronic;
        InvoicedResponsibleMemberId = responsibleMemberId;
        Touch(now);
        return true;
    }

    /// <summary>Si el cobro lleva esa factura electrónica y está pagado, es 422 <c>paid</c>: primero se quita el pago, como con una a mano. En
    /// cualquier otro caso no hace nada. Se pregunta antes de ir al proveedor a confirmar una anulación.</summary>
    public void EnsureElectronicInvoiceReleasable(string number)
    {
        if (CarriesElectronicInvoice(NormalizeInvoiceNumber(number)) && Status == ProjectChargeStatus.Paid)
        {
            throw PaidError("The invoice of a paid charge cannot be annulled; remove the payment first.");
        }
    }

    /// <summary>La factura electrónica se anuló en el proveedor: el cobro vuelve a <see cref="ProjectChargeStatus.Confirmed"/> y guarda por qué.
    /// Devuelve <c>false</c> sin tocar nada si no lleva ese número con origen electrónico. Uno pagado es 422 <c>paid</c>.</summary>
    public bool ReleaseElectronicInvoice(string number, DateTimeOffset now)
    {
        var normalized = NormalizeInvoiceNumber(number);
        EnsureElectronicInvoiceReleasable(normalized);
        if (!CarriesElectronicInvoice(normalized))
        {
            return false;
        }

        Status = ProjectChargeStatus.Confirmed;
        InvoiceNumber = null;
        InvoiceIssuedOn = null;
        InvoiceSource = null;
        InvoicedResponsibleMemberId = null;
        InvoiceRemovedReason = $"Factura electrónica {normalized} anulada.";
        InvoiceRemovedAt = now;
        Touch(now);
        return true;
    }

    // Un id vacío es un error de programación, no un 422: quien factura siempre tiene un proyecto con responsable.
    private static void EnsureResponsible(Guid responsibleMemberId)
    {
        if (responsibleMemberId == Guid.Empty)
        {
            throw new ArgumentException("The responsible member is required.", nameof(responsibleMemberId));
        }
    }

    /// <summary>Si el cobro lleva esa factura electrónica.</summary>
    public bool CarriesElectronicInvoice(string number) =>
        InvoiceSource == ProjectInvoiceSource.Electronic && InvoiceNumber == number?.Trim();

    private ProjectsDomainException FirstBlockerError(ProjectInvoiceGate gate) => InvoiceBlockers(gate)[0] switch
    {
        ProjectsErrorCodes.ChargeInvoiceElectronic => ElectronicInvoiceError(),
        ProjectsErrorCodes.ChargePreInvoiceNotAccepted => new ProjectsDomainException(
            ProjectsErrorCodes.ChargePreInvoiceNotAccepted, "The pre-invoice of this charge has not been accepted."),
        _ => new ProjectsDomainException(
            ProjectsErrorCodes.ChargePurchaseOrderRequired, "The project requires a purchase order in force to invoice this charge."),
    };

    /// <summary>
    /// Quita la factura escrita a mano, con su motivo (recortado, que queda guardado): el cobro vuelve a <see cref="ProjectChargeStatus.Confirmed"/>
    /// y se puede anular de nuevo. Mira primero el pago: uno pagado es 422 <c>paid</c> (primero se quita el pago), también si la factura es
    /// electrónica; una electrónica sin pagar, <c>invoice_electronic</c>, y uno sin factura, <c>not_invoiced</c>. Falla antes de tocar nada.
    /// </summary>
    public void RemoveInvoice(string reason, DateTimeOffset now)
    {
        var normalized = NormalizeReason(reason);
        if (!CanRemoveInvoice)
        {
            throw InvoiceChangeNotAllowed("The invoice of a paid charge cannot be removed; remove the payment first.", NotInvoiced());
        }

        Status = ProjectChargeStatus.Confirmed;
        InvoiceNumber = null;
        InvoiceIssuedOn = null;
        InvoiceSource = null;
        InvoicedResponsibleMemberId = null;
        InvoiceRemovedReason = normalized;
        InvoiceRemovedAt = now;
        Touch(now);
    }

    /// <summary>
    /// Antes de marcar el pago (tarjeta 753): uno facturado cuya factura electrónica ya está anulada es 422 <c>not_invoiced</c>, porque esa
    /// factura se va a soltar. Corregir la fecha o la nota de uno ya pagado no lo mira.
    /// </summary>
    public void EnsureInvoiceInForce(IReadOnlySet<string> annulledInvoices)
    {
        ArgumentNullException.ThrowIfNull(annulledInvoices);
        if (CanMarkPaid && InvoiceSource == ProjectInvoiceSource.Electronic && annulledInvoices.Contains(InvoiceNumber!))
        {
            throw NotInvoiced();
        }
    }

    /// <summary>
    /// Marca el pago: sólo un cobro facturado pasa a <see cref="ProjectChargeStatus.Paid"/>, también el del anticipo y también si la factura es
    /// electrónica (el pago no la toca). Sobre uno ya pagado corrige la fecha o la nota, y devuelve <c>false</c> sin tocar nada si son las mismas.
    /// El estado se mira antes que la fecha: uno sin facturar es 422 <c>not_invoiced</c>, y una fecha posterior a <paramref name="today"/> (la del
    /// tenant, no la de la máquina) es 422 <c>validation.failed</c> en <c>paidOn</c>. Falla antes de tocar nada.
    /// </summary>
    public bool SetPayment(DateOnly paidOn, string? note, DateOnly today, DateTimeOffset now)
    {
        if (!CanMarkPaid && !CanEditPayment)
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
        if (CanEditPayment && PaidOn == paidOn && PaymentNote == normalized)
        {
            return false;
        }

        Status = ProjectChargeStatus.Paid;
        PaidOn = paidOn;
        PaymentNote = normalized;
        Touch(now);
        return true;
    }

    /// <summary>Sostiene el anticipo pagado del que otro cobro está descontando (tarjeta 655): sube su versión, así quitarle el pago en paralelo y
    /// esa confirmación no ganan las dos. Sólo uno <see cref="ProjectChargeStatus.Paid"/>.</summary>
    public void HoldAsAdvance(DateTimeOffset now)
    {
        if (Status != ProjectChargeStatus.Paid)
        {
            throw new InvalidOperationException($"A charge in status '{Status}' cannot be held as an advance.");
        }

        Touch(now);
    }

    /// <summary>
    /// Quita el pago: el cobro pagado vuelve a <see cref="ProjectChargeStatus.Invoiced"/> con la misma factura. Uno facturado y sin pago ya está
    /// como se pidió: devuelve <c>false</c> sin tocar nada. Uno sin facturar es 422 <c>not_invoiced</c>. Un anticipo ya descontado en algún cobro
    /// vigente (<paramref name="advanceInUse"/>, que responde Application con <see cref="ProjectAdvance.IsInUse"/>) es 422 <c>advance_applied</c>
    /// (tarjeta 655). Falla antes de tocar nada.
    /// </summary>
    public bool RemovePayment(bool advanceInUse, DateTimeOffset now)
    {
        if (CanMarkPaid)
        {
            return false;
        }

        if (!CanRemovePayment)
        {
            throw NotInvoiced();
        }

        if (advanceInUse)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ChargeAdvanceApplied,
                "The advance is already discounted on other charges; void them before removing its payment.");
        }

        Status = ProjectChargeStatus.Invoiced;
        PaidOn = null;
        PaymentNote = null;
        Touch(now);
        return true;
    }

    /// <summary>La cuenta de <paramref name="payee"/> que vale para este cobro: un cobro por horas congela su empresa, y la cuenta de otra no es
    /// de quien factura ese cobro.</summary>
    public ProjectBillingAccount? AccountOf(ProjectBillingPayee payee) =>
        BillingCompanyId is { } frozen && payee.CompanyId != frozen ? null : payee.Account;

    private ProjectsDomainException GeneratePreInvoiceNotAllowed(bool preInvoiceRequired) => Status switch
    {
        ProjectChargeStatus.Draft or ProjectChargeStatus.Voided =>
            new ProjectsDomainException(ProjectsErrorCodes.ChargeNotConfirmed, "Only a confirmed charge gets a pre-invoice."),
        ProjectChargeStatus.Invoiced =>
            new ProjectsDomainException(ProjectsErrorCodes.ChargeInvoiced, "An invoiced charge gets no pre-invoice."),
        ProjectChargeStatus.Paid => PaidError("A paid charge gets no pre-invoice."),
        _ when !RequiresPreInvoice(preInvoiceRequired) =>
            new ProjectsDomainException(ProjectsErrorCodes.PreInvoiceNotEnabled, "This project does not use pre-invoices."),
        _ => new ProjectsDomainException(
            ProjectsErrorCodes.PreInvoiceAlreadyGenerated, "The charge already has a pre-invoice in force."),
    };

    private static ProjectsDomainException PreInvoiceClosed() =>
        new(ProjectsErrorCodes.PreInvoiceClosed, "There is no pre-invoice that admits this operation.");

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }

    /// <summary>El error de un <see cref="Void"/> que el estado no permite.</summary>
    private Exception VoidNotAllowed() => Status switch
    {
        ProjectChargeStatus.Voided => new ProjectsDomainException(ProjectsErrorCodes.ChargeAlreadyVoided, "The charge is already voided."),
        ProjectChargeStatus.Invoiced => new ProjectsDomainException(ProjectsErrorCodes.ChargeInvoiced, "An invoiced charge cannot be voided."),
        ProjectChargeStatus.Paid => new ProjectsDomainException(ProjectsErrorCodes.ChargePaid, "A paid charge cannot be voided."),
        // Confirmado y sin poder anularse: sólo lo frena la factura electrónica vigente.
        ProjectChargeStatus.Confirmed => ElectronicInvoiceError(),
        // Un borrador no se anula: se borra (tarjeta 651). Igual que facturarlo, es «no confirmado».
        ProjectChargeStatus.Draft => new ProjectsDomainException(ProjectsErrorCodes.ChargeNotConfirmed, "A draft charge cannot be voided."),
        _ => new InvalidOperationException($"A charge in status '{Status}' cannot be voided."),
    };

    /// <summary>
    /// El error de una factura que no se puede escribir, corregir ni quitar: el pago se mira antes que el origen. En <c>Invoiced</c> lo único que
    /// frena las dos acciones es el origen electrónico; si <see cref="CanEditInvoice"/> o <see cref="CanRemoveInvoice"/> ganan otra condición,
    /// este caso se revisa.
    /// </summary>
    private ProjectsDomainException InvoiceChangeNotAllowed(string paidMessage, ProjectsDomainException otherwise) => Status switch
    {
        ProjectChargeStatus.Paid => PaidError(paidMessage),
        ProjectChargeStatus.Invoiced => ElectronicInvoiceError(),
        _ => otherwise,
    };

    private static ProjectsDomainException ElectronicInvoiceError() =>
        new(ProjectsErrorCodes.ChargeInvoiceElectronic, "An electronic invoice is not changed by hand.");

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
