namespace Modules.Projects.Application;

// Backend for frontend: el motivo de cada decisión discutible va acá, porque desde el servidor no se ve la pantalla que la obligó.
// Spec 2026-12-22 (tarjeta 631). Dinero antes de IVA, salvo TaxAmount y Total.

/// <summary>
/// El plan de cobro de un proyecto, lo que la pestaña Cobros dibuja. <c>BillingMode</c> viaja por nombre (<c>Fixed</c>, <c>Executed</c>).
/// <c>Currency</c> es la de la cotización, o la de la empresa en un proyecto en blanco. <c>CutDay</c> (1 a 28) es siempre <c>null</c> por
/// ahora, porque nada lo guarda todavía, y <c>null</c> ya significa «último día del mes». <c>NextCutOn</c> sólo existe en
/// <c>Executed</c> (el último día del mes en curso, en la zona de la empresa); en <c>Fixed</c> no hay corte y es <c>null</c>.
/// <c>Milestones</c>, <c>Charges</c> y <c>AllowedActions</c> viajan completas, también vacías. <c>Charges</c> trae todos los cobros del
/// proyecto, también los anulados, del más nuevo al más viejo: lo anulado es historial, con su motivo. <c>AllowedActions</c> (<c>ChargeMilestone</c>,
/// <c>VoidMilestone</c>, <c>ChargeSupport</c>) es lo que se puede hacer con lo que nadie ha tocado todavía (<c>ChargeId</c> en <c>null</c>), y
/// sale vacía si no queda nada así; las acciones de un cobro viajan en el cobro. <c>Version</c> es la de los ajustes de cobro, que todavía no
/// tienen fila, así que es 0 (convención <c>IfMatchZero</c>); no es la versión del tablero ni la de un cobro (esa va en cada cobro), para que
/// cobrar no choque con mover historias.
/// </summary>
public sealed record ProjectBillingDto(
    string BillingMode,
    string Currency,
    int? CutDay,
    DateOnly? NextCutOn,
    IReadOnlyList<ProjectBillingMilestoneDto> Milestones,
    ProjectBillingSupportDto? Support,
    IReadOnlyList<ProjectChargeDto> Charges,
    ProjectBillingTotalsDto Totals,
    IReadOnlyList<string> AllowedActions,
    int Version);

/// <summary>
/// Un hito del plan de pagos con sus montos congelados al aprobar la cotización: no se recalculan aunque el precio guardado cambie.
/// <c>Percent</c> es <c>null</c> si el hito se acordó por monto (incluido el de una fase opcional aceptada): no se deriva un porcentaje que
/// nadie acordó. <c>Total</c> es <c>Base + TaxAmount</c>, calculado acá para que la pantalla no sume. <c>ChargeId</c> es el cobro más reciente del hito
/// (el de número mayor), también si está anulado: así la pantalla sabe que el hito está anulado sin buscar en la lista. Es <c>null</c> si nadie
/// lo ha tocado, y sólo eso cuenta como «por cobrar».
/// </summary>
public sealed record ProjectBillingMilestoneDto(
    Guid Id,
    string Name,
    string Trigger,
    Guid? PhaseId,
    DateOnly? Date,
    decimal? Percent,
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount,
    decimal Total,
    Guid? ChargeId);

/// <summary>El soporte posterior con precio, con los montos congelados y los mismos nombres que un hito (se cobra al cierre). Los días de
/// soporte no viajan. <c>null</c> en <c>ProjectBillingDto</c> si no hay soporte con precio. <c>ChargeId</c> sigue la misma regla que el de un hito.</summary>
public sealed record ProjectBillingSupportDto(
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount,
    decimal Total,
    Guid? ChargeId);

/// <summary>
/// Un cobro (<c>ProjectCharge</c>), tal como la pestaña Cobros lo dibuja (spec 2026-12-22, tarjeta 633). <c>Kind</c> (<c>Milestone</c>,
/// <c>Support</c>, <c>Executed</c>, <c>OutOfScope</c>) y <c>Status</c> (<c>Draft</c>, <c>Confirmed</c>, <c>Invoiced</c>, <c>Paid</c>,
/// <c>Voided</c>) viajan por nombre: el diccionario lo tiene el frontend. <c>Total</c> es <c>Base + TaxAmount</c>, calculado acá para que la
/// pantalla no sume; la moneda no viaja porque ya está en la raíz de <see cref="ProjectBillingDto"/>. Los montos son los congelados al
/// aprobar la cotización. <c>MilestoneId</c> es <c>null</c> en el soporte. Cada <c>null</c> significa «no aplica todavía»: <c>Invoice</c> y
/// <c>Payment</c> salen siempre <c>null</c> y <c>PeriodFrom</c> y <c>PeriodTo</c> también, porque sus columnas llegan con la rebanada que
/// los escribe (la factura y el pago, y los cobros por horas), y se declaran ya para que la pantalla no cambie de forma después.
/// <c>VoidReason</c> y <c>VoidedAt</c> sólo existen en un cobro anulado, que sigue en la lista como historial. <c>CreatedByName</c> es quien
/// marcó, o <c>null</c> si no tenía membresía activa; quién anuló queda en la auditoría. <c>AllowedActions</c> (<c>Void</c>, <c>Charge</c>)
/// sale ya decidido del servidor: <c>Void</c> en uno <c>Confirmed</c>, y <c>Charge</c> (volver a marcar) en uno <c>Voided</c> sólo si es el más
/// reciente de su hito o del soporte. <c>Version</c> es el token de concurrencia de este cobro y es lo que va en el <c>If-Match</c> de anularlo.
/// </summary>
public sealed record ProjectChargeDto(
    Guid Id,
    long Number,
    string Kind,
    string Status,
    string Concept,
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount,
    decimal Total,
    Guid? MilestoneId,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo,
    object? Invoice,
    object? Payment,
    string? VoidReason,
    DateTimeOffset? VoidedAt,
    DateTimeOffset CreatedAt,
    string? CreatedByName,
    IReadOnlyList<string> AllowedActions,
    long Version);

/// <summary>
/// Los totales, antes de IVA. <c>Agreed</c> es la suma de la base de los hitos y del soporte, y es <c>null</c> en <c>Executed</c> (no hay nada
/// acordado de antemano). <c>Charged</c> suma la base de los cobros <c>Confirmed</c>, <c>Invoiced</c> y <c>Paid</c>, y <c>Paid</c> la de los
/// <c>Paid</c>: un cobro anulado no cuenta en ninguno. <c>Pending</c> es la suma de la base de los hitos y del soporte que nadie ha tocado
/// (<c>ChargeId</c> en <c>null</c>): lo anulado no vuelve a esa suma, y al marcarlo de nuevo pasa a <c>Charged</c>. Las horas por cobrar no
/// entran todavía.
/// </summary>
public sealed record ProjectBillingTotalsDto(decimal? Agreed, decimal Charged, decimal Paid, decimal Pending);
