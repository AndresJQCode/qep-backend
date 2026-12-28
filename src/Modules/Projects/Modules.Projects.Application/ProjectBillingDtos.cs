using Modules.Projects.Domain;

namespace Modules.Projects.Application;

// Backend for frontend: el motivo de cada decisión discutible va acá, porque desde el servidor no se ve la pantalla que la obligó.
// Spec 2026-12-22 (tarjeta 631). Dinero antes de IVA, salvo TaxAmount y Total.
// Desde la tarjeta 655 los montos de un cobro por horas vienen después de descontar el anticipo.

/// <summary>
/// El plan de cobro de un proyecto, lo que la pestaña Cobros dibuja. <c>BillingMode</c> viaja por nombre (<c>Fixed</c>, <c>Executed</c>).
/// <c>Currency</c> es la de la cotización, o la de la empresa en un proyecto en blanco. <c>CutDay</c> (1 a 28) es el que acordó
/// la cotización (tarjeta 648), y <c>null</c> significa «último día del mes». <c>NextCutOn</c> sólo existe en <c>Executed</c> (el próximo corte con
/// ese día, desde hoy en la zona de la empresa; hoy mismo si hoy es el día de corte); en <c>Fixed</c> no hay corte y es <c>null</c>. La vista de
/// horas sin cobrar usa el mismo día: si no, las dos pantallas darían cortes distintos. Desde la tarjeta 650 el corte es el vigente (el cambiado
/// en <c>PUT …/billing/settings</c>, o el de la cotización) y viajan <c>BillingCompany</c> y <c>BillingAccount</c>: sin ellos el formulario no
/// puede mostrar lo guardado.
/// <c>Milestones</c>, <c>Charges</c> y <c>AllowedActions</c> viajan completas, también vacías. <c>Charges</c> trae todos los cobros del
/// proyecto, también los anulados, del más nuevo al más viejo: lo anulado es historial, con su motivo. <c>AllowedActions</c> (<c>ChargeMilestone</c>,
/// <c>VoidMilestone</c>, <c>ChargeSupport</c>) es lo que se puede hacer con lo que nadie ha tocado todavía (<c>ChargeId</c> en <c>null</c>), y
/// sale vacía si no queda nada así; en un proyecto por lo ejecutado suma <c>EditBillingSettings</c>, <c>ChooseBillingCompany</c> (en blanco) y
/// <c>CreateChargeDraft</c> (sin borrador abierto) (tarjeta 650). Las acciones de un cobro viajan en el cobro. <c>Version</c> es la de los ajustes de cobro del proyecto: 0
/// mientras no tengan fila (convención <c>IfMatchZero</c>) y la que sube cada vez que se guarda el equipo (<c>PUT …/team</c>, que la pide en el
/// <c>If-Match</c> y la devuelve igual en su cuerpo); no es la versión del tablero ni la de un cobro (esa va en cada cobro), para que cobrar no
/// choque con mover historias. <c>Advance</c> es el anticipo por descontar (tarjeta 655), <c>null</c> si no hay. <c>PreInvoiceEnabled</c> (tarjeta
/// 658) es la opción guardada: <c>PUT …/billing/settings</c> responde este cuerpo y sin él la pantalla no puede mostrar lo guardado.
/// <c>AllowedActions</c> suma <c>EditBillingSettings</c> también en precio fijo (la opción se activa ahí) y <c>ChooseBillingAccount</c> con
/// cotización que trae empresa y no cuenta. <c>PurchaseOrderRequired</c> (tarjeta 664) es la otra opción guardada, por lo mismo que
/// <c>PreInvoiceEnabled</c>: <c>PUT …/billing/settings</c> responde este cuerpo y sin él la pantalla no puede mostrar lo guardado.
/// </summary>
public sealed record ProjectBillingDto(
    string BillingMode,
    string Currency,
    int? CutDay,
    DateOnly? NextCutOn,
    ProjectBillingCompanyDto? BillingCompany,
    ProjectBillingAccountDto? BillingAccount,
    IReadOnlyList<ProjectBillingMilestoneDto> Milestones,
    ProjectBillingSupportDto? Support,
    IReadOnlyList<ProjectChargeDto> Charges,
    ProjectBillingTotalsDto Totals,
    IReadOnlyList<string> AllowedActions,
    long Version,
    ProjectAdvanceDto? Advance,
    bool PreInvoiceEnabled,
    bool PurchaseOrderRequired);

/// <summary>
/// El anticipo de un proyecto por lo ejecutado, antes de IVA (tarjeta 655). Las cifras viajan ya restadas, para que la pantalla dibuje
/// recibido, ya descontado, descontado aquí y saldo sin calcular nada, y siempre cuadran: <c>Received</c> es la base del anticipo pagado (0 si no
/// se ha pagado, con <c>ReceivedOn</c> en <c>null</c>); <c>Applied</c>, lo descontado en los cobros vigentes (en el detalle de un cobro, en los
/// <b>demás</b>); <c>AppliedHere</c>, lo que descuenta este cobro (calculado en un borrador, congelado en los demás, 0 en uno de hito o de
/// soporte) y <c>null</c> en el plan, que no es un cobro; <c>Balance</c>, lo que queda después: en un borrador, lo que quedará al confirmarlo (el
/// plan todavía no lo cuenta), y en un anulado, <c>Received − Applied</c>. El objeto entero es <c>null</c> cuando no hay anticipo que descontar
/// (por cotización, en blanco o sin hito de anticipo); con hito y sin pago va en ceros.
/// <para><c>AppliedHereTaxable</c> y <c>AppliedHereExempt</c> (tarjeta 724) son la parte de <c>AppliedHere</c> que se le quitó a la base gravada
/// (todas las tasas mayores que 0) y a la exenta: suman <c>AppliedHere</c> y son <c>null</c> cuando él lo es. Viajan porque las bases del cobro ya
/// vienen netas y la pantalla muestra cuánto se le descontó a cada una sin calcularlo.</para>
/// </summary>
public sealed record ProjectAdvanceDto(
    decimal Received,
    DateOnly? ReceivedOn,
    decimal Applied,
    decimal? AppliedHere,
    decimal? AppliedHereTaxable,
    decimal? AppliedHereExempt,
    decimal Balance)
{
    /// <summary>El único sitio donde se resta el saldo. <paramref name="voided"/>: un anulado muestra lo que había descontado, pero ya no cuenta.</summary>
    public static ProjectAdvanceDto? Of(ProjectAdvanceFunds? funds, ProjectAdvanceSplit? here, bool voided = false) =>
        funds is null
            ? null
            : new ProjectAdvanceDto(
                funds.Received,
                funds.ReceivedOn,
                funds.Applied,
                here?.Total,
                here?.Taxable,
                here?.Exempt,
                funds.Received - funds.Applied - (voided ? 0m : here?.Total ?? 0m));
}

/// <summary>La empresa que factura. <c>ChargesVat</c> es el congelado en la cotización, o el de la empresa hoy en un proyecto en blanco.</summary>
public sealed record ProjectBillingCompanyDto(Guid Id, string Name, bool ChargesVat);

/// <summary>La cuenta de cobro, con los mismos nombres del cuerpo que la escribe: una cuenta de empresa no tiene id.</summary>
public sealed record ProjectBillingAccountDto(string BankName, string AccountNumber, string Currency)
{
    public static ProjectBillingAccountDto? Of(ProjectBillingAccount? account) =>
        account is null ? null : new ProjectBillingAccountDto(account.BankName, account.AccountNumber, account.Currency);
}

/// <summary>
/// Los montos de lo que se cobra del plan (un hito o el soporte), congelados al aprobar la cotización: no se recalculan aunque el precio guardado
/// cambie. Es un solo tipo para el hito y el soporte (tarjeta 681) y <c>System.Text.Json</c> escribe sus propiedades planas, después de las
/// propias del hito: el JSON es el mismo de antes. No es un record posicional a propósito: los parámetros del constructor no deben volverse
/// propiedades, o saldrían en el JSON. <c>Total</c> es <c>Base + TaxAmount</c>, calculado acá, en el único sitio, para que la pantalla no sume.
/// <c>ChargeId</c> es el cobro más reciente del hito o del soporte (el de número mayor), también si está anulado: así la pantalla sabe que
/// está anulado sin buscar en la lista. Es <c>null</c> si nadie lo ha tocado, y sólo eso cuenta como «por cobrar».
/// </summary>
public abstract record ProjectBillingAmountsDto
{
    protected ProjectBillingAmountsDto(ProjectsBillingAmounts amounts, Guid? chargeId)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        Base = amounts.Base;
        TaxableBase = amounts.TaxableBase;
        ExemptBase = amounts.ExemptBase;
        TaxAmount = amounts.TaxAmount;
        Total = amounts.Base + amounts.TaxAmount;
        ChargeId = chargeId;
    }

    public decimal Base { get; }

    public decimal TaxableBase { get; }

    public decimal ExemptBase { get; }

    public decimal TaxAmount { get; }

    public decimal Total { get; }

    public Guid? ChargeId { get; }
}

/// <summary>
/// Un hito del plan de pagos. <c>Percent</c> es <c>null</c> si el hito se acordó por monto (incluido el de una fase opcional aceptada o el de
/// una agregada después como monto fijo): no se deriva un porcentaje que nadie acordó. Cuando una fase agregada después pidió recalcular
/// (tarjeta 670), los aprobados y esos agregados muestran su parte de la suma de sus bases; los montos no cambian. <c>Trigger</c> viaja por nombre (<c>Approval</c>, <c>PhaseDelivery</c>, <c>Closing</c>, <c>Date</c>).
/// Los montos y <c>ChargeId</c> están en <see cref="ProjectBillingAmountsDto"/>.
/// </summary>
public sealed record ProjectBillingMilestoneDto : ProjectBillingAmountsDto
{
    public ProjectBillingMilestoneDto(ProjectsBillingMilestone milestone, Guid? chargeId)
        : base(AmountsOf(milestone), chargeId)
    {
        Id = milestone.Id;
        Name = milestone.Name;
        Trigger = milestone.Trigger.ToString();
        PhaseId = milestone.PhaseId;
        Date = milestone.Date;
        Percent = milestone.Percent;
    }

    private static ProjectsBillingAmounts AmountsOf(ProjectsBillingMilestone milestone)
    {
        ArgumentNullException.ThrowIfNull(milestone);
        return milestone.Amounts;
    }

    public Guid Id { get; }

    public string Name { get; }

    public string Trigger { get; }

    public Guid? PhaseId { get; }

    public DateOnly? Date { get; }

    public decimal? Percent { get; }
}

/// <summary>El soporte posterior con precio, con los montos congelados y los mismos nombres que un hito (se cobra al cierre). Los días de
/// soporte no viajan. <c>null</c> en <c>ProjectBillingDto</c> si no hay soporte con precio.</summary>
public sealed record ProjectBillingSupportDto : ProjectBillingAmountsDto
{
    public ProjectBillingSupportDto(ProjectsBillingAmounts amounts, Guid? chargeId)
        : base(amounts, chargeId)
    {
    }
}

/// <summary>
/// Un cobro (<c>ProjectCharge</c>), tal como la pestaña Cobros lo dibuja (spec 2026-12-22, tarjeta 633). <c>Kind</c> (<c>Milestone</c>,
/// <c>Support</c>, <c>Executed</c>, <c>OutOfScope</c>) y <c>Status</c> (<c>Draft</c>, <c>Confirmed</c>, <c>Invoiced</c>, <c>Paid</c>,
/// <c>Voided</c>) viajan por nombre: el diccionario lo tiene el frontend. <c>Total</c> es <c>Base + TaxAmount</c>, calculado acá para que la
/// pantalla no sume. <c>Currency</c> es la moneda del propio cobro, que puede no ser la de la raíz de <see cref="ProjectBillingDto"/>: en
/// <c>charges[]</c> puede haber cobros de otra moneda (ver <c>totals.otherCurrencies</c>). Los montos son los congelados al
/// aprobar la cotización. <c>MilestoneId</c> es <c>null</c> en el soporte. Cada <c>null</c> significa «no aplica todavía»: <c>Invoice</c> es
/// <c>null</c> hasta que el cobro se factura y <c>Payment</c> hasta que se paga (tarjeta 635), y <c>PeriodFrom</c> y <c>PeriodTo</c> son
/// <c>null</c> sólo en un hito, en el soporte y en un cobro fuera del alcance (<c>OutOfScope</c> no tiene corte: cobra todo lo pendiente); un
/// cobro por lo ejecutado los trae. <c>Invoice</c> no dice de dónde salió la factura (a mano o electrónica): la pantalla decide con <c>AllowedActions</c>, que ya
/// separa corregir (<c>EditInvoice</c>, <c>EditPayment</c>) de marcar (<c>Invoice</c>, <c>MarkPaid</c>), y así no conoce el enum del servidor.
/// <c>VoidReason</c> y <c>VoidedAt</c> sólo existen en un cobro anulado, que sigue en la lista como historial. <c>CreatedByName</c> es quien
/// marcó, o <c>null</c> si no tenía membresía activa; quién anuló, facturó o registró el pago queda en la auditoría. <c>AllowedActions</c>
/// sale ya decidido del servidor: en un borrador, <c>EditLines</c>, <c>Confirm</c> y <c>Delete</c> (tarjeta 651; <c>Confirm</c> también sin líneas
/// incluidas: confirmarlo así es 422); en uno <c>Confirmed</c>, <c>Void</c> e <c>Invoice</c>; en uno <c>Invoiced</c> a mano, <c>EditInvoice</c>,
/// <c>RemoveInvoice</c> y <c>MarkPaid</c>, y si la factura es electrónica sólo <c>MarkPaid</c>; en uno <c>Paid</c>, <c>EditPayment</c> y
/// <c>RemovePayment</c> (la factura de un cobro pagado no se toca: primero se quita el pago); y <c>Charge</c> (volver a marcar) en uno
/// <c>Voided</c> sólo si es el más reciente de su hito o del soporte. <c>Version</c> es el token de concurrencia de este cobro y es lo que va
/// en el <c>If-Match</c> de anularlo, facturarlo, pagarlo y quitarlos.
/// <para><c>PreInvoice</c> (tarjeta 658) es la prefactura más reciente, también si ya es final, y <c>null</c> si nunca tuvo. Con la opción activa,
/// un cobro <c>Confirmed</c> ofrece <c>GeneratePreInvoice</c>, o <c>RespondPreInvoice</c> y <c>VoidPreInvoice</c> con una vigente, entre
/// <c>Void</c> e <c>Invoice</c>; <c>Invoice</c> sólo sale con la aceptada. Con una factura electrónica viva (también una sin confirmar), la
/// aceptada no ofrece <c>VoidPreInvoice</c> (tarjeta 740).</para>
/// <para><c>Note</c> (tarjeta 668) es la nota para el cliente que se escribe en el borrador y queda congelada al confirmar; <c>null</c> si no
/// hay. Viaja para que el formulario muestre lo guardado: sin ella, guardar las líneas la borraría a ciegas o no habría cómo editarla.</para>
/// </summary>
public sealed record ProjectChargeDto(
    Guid Id,
    long Number,
    string Kind,
    string Status,
    string Concept,
    string Currency,
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount,
    decimal Total,
    Guid? MilestoneId,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo,
    ProjectChargeInvoiceDto? Invoice,
    ProjectChargePaymentDto? Payment,
    ProjectPreInvoiceDto? PreInvoice,
    ProjectChargePurchaseOrderDto? PurchaseOrder,
    string? Note,
    string? VoidReason,
    DateTimeOffset? VoidedAt,
    DateTimeOffset CreatedAt,
    string? CreatedByName,
    IReadOnlyList<string> AllowedActions,
    long Version);

/// <summary>
/// El detalle de un cobro (tarjeta 650), la pantalla del borrador. El cobro va anidado en <c>Charge</c> para reutilizar <see cref="ProjectChargeDto"/>
/// tal cual; el desglose del total son sus montos más <c>Taxes</c>, una fila por tasa. Las cuatro listas viajan completas, también vacías (un cobro de
/// hito o de soporte no tiene líneas). <c>Currency</c> es la del cobro. En un cobro por horas confirmado (y facturado, pagado o anulado) las líneas,
/// las fases, los impuestos y la empresa son los congelados al confirmar y <c>Unpriceable</c> viaja vacía (tarjeta 651). Los montos del cobro y
/// <c>Taxes</c> son después del anticipo (<c>Advance</c>, tarjeta 655); <c>Lines</c> y las fases muestran el trabajo sin descontar, así que la suma de
/// <c>ThisCharge</c> es <c>Charge.Base + Advance.AppliedHere</c>. <c>CutDay</c> y <c>NextCutOn</c> (tarjeta 725) son el corte vigente HOY del
/// proyecto, con el mismo significado que en <c>GET …/billing</c>, para que la pantalla no pida las dos cosas al dibujar el encabezado:
/// <c>CutDay</c> <c>null</c> es el último día del mes si <c>NextCutOn</c> trae fecha, y <c>NextCutOn</c> <c>null</c> es un proyecto que no es
/// por lo ejecutado. También en un cobro confirmado: el período que cubrió ya va en <c>Charge</c>.
/// </summary>
public sealed record ProjectChargeDetailDto(
    ProjectChargeDto Charge,
    string Currency,
    ProjectBillingCompanyDto? BillingCompany,
    IReadOnlyList<ProjectChargeLineDto> Lines,
    IReadOnlyList<ProjectChargeUnpriceableDto> Unpriceable,
    IReadOnlyList<ProjectChargePhaseDto> Phases,
    IReadOnlyList<ProjectChargeTaxDto> Taxes,
    ProjectAdvanceDto? Advance,
    int? CutDay,
    DateOnly? NextCutOn);

/// <summary>Una hora del cobro, ya valorada. <c>RateSource</c> viaja por nombre (<c>Quoted</c>, <c>Settings</c>); <c>Included</c> es <c>false</c>
/// en la que la persona desmarcó del borrador (tarjeta 651): se muestra pero no suma; en un cobro confirmado siempre es <c>true</c>. <c>Late</c> es
/// una hora de un período anterior. <c>PhaseName</c> es el de la épica, o <c>null</c> sin ella.</summary>
public sealed record ProjectChargeLineDto(
    Guid TimeEntryId,
    Guid StoryId,
    string StoryKey,
    string StoryTitle,
    Guid? EpicId,
    string? PhaseName,
    Guid MemberId,
    string MemberName,
    Guid RoleId,
    string RoleName,
    DateOnly Date,
    int Minutes,
    decimal HourlyRate,
    string RateSource,
    Guid ServiceTypeId,
    string ServiceTypeName,
    int TaxPercentage,
    decimal Value,
    bool Included,
    bool Late);

/// <summary>Una hora que no se puede valorar, con su razón (<c>NoRole</c>, <c>NoRate</c>, <c>NoServiceType</c>) y lo necesario para que la pantalla
/// diga a dónde ir a corregirla. No entra al total. <c>Excluded</c> es <c>true</c> en la que la persona tiene desmarcada del borrador (tarjeta 881):
/// la lista de <c>PUT …/lines</c> es completa, así que sin este campo la pantalla no la reenviaría y el siguiente guardado borraría su exclusión.
/// No cambia los totales: una hora sin precio nunca suma.</summary>
public sealed record ProjectChargeUnpriceableDto(
    Guid TimeEntryId,
    Guid StoryId,
    string StoryKey,
    string StoryTitle,
    Guid MemberId,
    string MemberName,
    DateOnly Date,
    int Minutes,
    string Reason,
    bool Excluded);

/// <summary>Lo estimado, lo ya cobrado y este cobro de una fase, antes de IVA. <c>Estimated</c> y <c>Percent</c> son <c>null</c> sin estimado (épica
/// creada aquí, proyecto en blanco o un rol sin tarifa); <c>EpicId</c> y <c>Name</c> nulos son las horas sin épica.</summary>
public sealed record ProjectChargePhaseDto(
    Guid? EpicId, string? Name, decimal? Estimated, decimal Billed, decimal ThisCharge, decimal? Percent, bool OverEstimate);

public sealed record ProjectChargeTaxDto(int TaxPercentage, decimal Base, decimal TaxAmount);

/// <summary>La prefactura de un cobro (tarjeta 658). <c>Status</c> (<c>Generated</c>, <c>Sent</c>, <c>Accepted</c>, <c>ChangesRequested</c>,
/// <c>Voided</c>) y <c>RespondedBy</c> (<c>Client</c>, <c>Member</c>) viajan por nombre. <c>SentAt</c> es la última vez que salió por
/// correo (tarjeta 659), <c>null</c> si nunca salió. <c>BillingAccount</c> es la cuenta congelada, con el mismo cuerpo
/// que la de los ajustes porque una cuenta de empresa no tiene id; <c>null</c> es que no hay cuenta, y la pantalla lo tiene que decir. El motivo de
/// anular se guarda y no viaja.</summary>
public sealed record ProjectPreInvoiceDto(
    long Number,
    string Status,
    DateTimeOffset? SentAt,
    DateTimeOffset? RespondedAt,
    string? RespondedBy,
    string? Comment,
    ProjectBillingAccountDto? BillingAccount);

/// <summary>La factura de un cobro: el número y la fecha que se escribieron, con los mismos nombres del cuerpo que los escribe (tarjeta 635).</summary>
public sealed record ProjectChargeInvoiceDto(string Number, DateOnly IssuedOn);

/// <summary>La orden de compra del cliente que lleva un cobro (tarjeta 664). <c>Voided</c> es <c>true</c> en un cobro facturado cuya orden se
/// anuló: la pantalla avisa sin tener que leer las órdenes.</summary>
public sealed record ProjectChargePurchaseOrderDto(Guid Id, string Number, bool Voided);

/// <summary>El pago de un cobro: la fecha y la nota (<c>null</c> si no se escribió), con los mismos nombres del cuerpo que los escribe.</summary>
public sealed record ProjectChargePaymentDto(DateOnly PaidOn, string? Note);

/// <summary>
/// Los totales, antes de IVA. <c>Agreed</c> es la suma de la base de los hitos y del soporte, y es <c>null</c> en <c>Executed</c> (no hay nada
/// acordado de antemano). Las bases ya vienen con el anticipo descontado (tarjeta 655), así que no se cuenta dos veces. <c>Charged</c> suma la base de los cobros <c>Confirmed</c>, <c>Invoiced</c> y <c>Paid</c>, y <c>Paid</c> la de los
/// <c>Paid</c>: un cobro anulado no cuenta en ninguno. El cobro fuera del alcance (<c>OutOfScope</c>, tarjeta 668) entra en <c>Charged</c> y en
/// <c>Paid</c> como cualquier otro, pero no en <c>Agreed</c>, que sigue siendo sólo lo del plan: por eso <c>Charged</c> puede superar a
/// <c>Agreed</c> y la pantalla no debe tratarlo como un tope. <c>Pending</c> es la suma de la base de los hitos y del soporte que nadie ha tocado
/// (<c>ChargeId</c> en <c>null</c>): lo anulado no vuelve a esa suma, y al marcarlo de nuevo pasa a <c>Charged</c>. Las horas por cobrar no
/// entran todavía. <c>Charged</c> y <c>Paid</c> son sólo de la moneda del plan; <c>OtherCurrencies</c> (tarjeta 731) trae lo de las demás, sin
/// convertir y casi siempre vacía: sin ella la pantalla dibujaría una lista de cobros que no suma el total (una empresa que cambió de moneda).
/// </summary>
public sealed record ProjectBillingTotalsDto(
    decimal? Agreed, decimal Charged, decimal Paid, decimal Pending, IReadOnlyList<ProjectBillingCurrencyTotalsDto> OtherCurrencies);

/// <summary>Lo cobrado y lo pagado, antes de IVA, en una moneda distinta de la del plan.</summary>
public sealed record ProjectBillingCurrencyTotalsDto(string Currency, decimal Charged, decimal Paid);
