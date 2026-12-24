namespace Modules.Notifications.Application;

/// <summary>
/// The event Quotations writes to the outbox when an estimator hands the scope of a project quotation to the lead (spec 2026-12-15).
/// Notifications does not reference Quotations, so the name is kept here once, for the bell; a parity test in Bootstrapper compares it
/// with the producer's copy.
/// </summary>
public static class ProjectQuotationEvents
{
    public const string ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1";
}
