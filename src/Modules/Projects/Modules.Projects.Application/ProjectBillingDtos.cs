namespace Modules.Projects.Application;

// Backend for frontend: el motivo de cada decisión discutible va acá, porque desde el servidor no se ve la pantalla que la obligó.
// Spec 2026-12-22 (tarjeta 631). Dinero antes de IVA, salvo TaxAmount y Total.

/// <summary>
/// El plan de cobro de un proyecto, lo que la pestaña Cobros dibuja. <c>BillingMode</c> viaja por nombre (<c>Fixed</c>, <c>Executed</c>).
/// <c>Currency</c> es la de la cotización, o la de la empresa en un proyecto en blanco. <c>CutDay</c> (1 a 28) es siempre <c>null</c> por
/// ahora, porque nada lo guarda todavía, y <c>null</c> ya significa «último día del mes». <c>NextCutOn</c> sólo existe en
/// <c>Executed</c> (el último día del mes en curso, en la zona de la empresa); en <c>Fixed</c> no hay corte y es <c>null</c>.
/// <c>Milestones</c>, <c>Charges</c> y <c>AllowedActions</c> viajan completas, también vacías. <c>Charges</c> sale vacía hasta que algo escriba
/// un cobro y <c>AllowedActions</c> sale vacía: no se anuncia una acción cuya ruta no existe. <c>Version</c> es la de los ajustes de cobro,
/// que todavía no tienen fila, así que es 0 (convención <c>IfMatchZero</c>); no es la versión del tablero, para que cobrar no choque con
/// mover historias.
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
/// nadie acordó. <c>Total</c> es <c>Base + TaxAmount</c>, calculado acá para que la pantalla no sume. <c>ChargeId</c> es el cobro del hito, o
/// <c>null</c> si todavía no se cobra.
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
/// soporte no viajan. <c>null</c> en <c>ProjectBillingDto</c> si no hay soporte con precio.</summary>
public sealed record ProjectBillingSupportDto(
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount,
    decimal Total,
    Guid? ChargeId);

/// <summary>Un cobro (<c>ProjectCharge</c>). Por ahora sólo lleva su id, que es lo que <c>ChargeId</c> referencia: los demás campos llegan con la
/// rebanada que lo escribe.</summary>
public sealed record ProjectChargeDto(Guid Id);

/// <summary>
/// Los totales, antes de IVA. <c>Agreed</c> es la suma de la base de los hitos y del soporte, y es <c>null</c> en <c>Executed</c> (no hay nada
/// acordado de antemano). <c>Charged</c> y <c>Paid</c> son 0 hasta que algo escriba un cobro. <c>Pending</c> es la suma de la base de los
/// hitos y del soporte que no tienen cobro; las horas por cobrar no entran todavía.
/// </summary>
public sealed record ProjectBillingTotalsDto(decimal? Agreed, decimal Charged, decimal Paid, decimal Pending);
