namespace Modules.Quotations.Application;

/// <summary>
/// Los eventos que la cotización de proyecto con plan escribe en el outbox (spec 2026-12-15 §2). Públicos porque la prueba de paridad
/// de Bootstrapper compara el nombre con la copia que lee Notifications: ningún módulo referencia al otro, y un nombre que cambia en
/// un solo lado deja al líder sin aviso y sin error.
/// </summary>
public static class ProjectQuotationEventNames
{
    /// <summary>«Pasar a precio»: el estimador entregó el alcance al líder.</summary>
    public const string ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1";
}
