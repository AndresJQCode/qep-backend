namespace Modules.Projects.Domain;

/// <summary>
/// Cómo se le cobra el proyecto al cliente (spec 2026-12-22, tarjeta 631). <see cref="Fixed"/> («Por cotización») sigue el plan de pagos
/// que la cotización dejó congelado al aprobarse; <see cref="Executed"/> («Por lo ejecutado») cobra las horas trabajadas. Un proyecto en
/// blanco siempre es <see cref="Executed"/>. Viaja por nombre. Se declara también en <c>Modules.Quotations.Domain</c>: Projects no
/// referencia Quotations, y el adaptador de Bootstrapper traduce uno al otro con un <c>switch</c> exhaustivo, nunca por número.
/// </summary>
public enum ProjectBillingMode
{
    Fixed,
    Executed
}
