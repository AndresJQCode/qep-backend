namespace Modules.Support.Application;

/// <summary>
/// Los nombres de los eventos de otros módulos que Soporte consume (spec 2026-12-15). Cada nombre es una copia del que publica
/// <c>Modules.Quotations</c> (<c>ProjectQuotationEventNames</c>): Soporte no referencia a Quotations, y
/// <c>ProjectQuotationTaskEventsParityTests</c> (Bootstrapper) amarra las dos copias con el literal del contrato.
/// </summary>
public static class SupportSubscribedEvents
{
    /// <summary>El primer guardado del alcance con horas de una cotización con tarea de estimación (<c>New → Open</c>).</summary>
    public const string EstimationStarted = "quotations.project-quotation.estimation-started.v1";

    /// <summary>La cotización pasó a precio (<c>New</c>, <c>Open</c> o <c>WaitingInternal</c> → <c>Resolved</c>).</summary>
    public const string ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1";

    /// <summary>La cotización volvió a estimación (<c>Resolved → Open</c>).</summary>
    public const string ReturnedToEstimation = "quotations.project-quotation.returned-to-estimation.v1";
}
