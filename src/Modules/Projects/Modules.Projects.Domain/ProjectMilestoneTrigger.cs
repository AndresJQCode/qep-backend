namespace Modules.Projects.Domain;

/// <summary>
/// Qué dispara el cobro de un hito del plan de pagos (tarjeta 681): la aprobación (<see cref="Approval"/>, el anticipo), la entrega de una fase
/// (<see cref="PhaseDelivery"/>), el cierre del proyecto (<see cref="Closing"/>) o una fecha (<see cref="Date"/>). Viaja por nombre. Se declara
/// también en <c>Modules.Quotations.Domain</c>: Projects no referencia Quotations, y el adaptador de Bootstrapper traduce uno al otro con un
/// <c>switch</c> por nombre, nunca por <c>ToString()</c>, <c>Enum.Parse</c> ni por número, para que un renombre allá no cambie el JSON sin
/// error de compilación.
/// </summary>
public enum ProjectMilestoneTrigger
{
    Approval,
    PhaseDelivery,
    Closing,
    Date
}
