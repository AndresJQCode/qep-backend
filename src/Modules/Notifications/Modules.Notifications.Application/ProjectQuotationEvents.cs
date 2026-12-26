namespace Modules.Notifications.Application;

/// <summary>
/// The events of a project quotation that Quotations writes to the outbox and the bell of the lead reads: the estimator hands him the
/// scope (spec 2026-12-15), the client asks for changes or rejects from the link (spec 792) and a sent quotation waits too long for an
/// answer or is about to expire (spec 796). Notifications does not reference
/// Quotations, so the names are kept here once; a parity test in Bootstrapper compares them with the producer's copies.
/// </summary>
public static class ProjectQuotationEvents
{
    public const string ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1";

    public const string ClientResponded = "quotations.project-quotation.client-responded.v1";

    public const string AwaitingReply = "quotations.project-quotation.awaiting-reply.v1";

    public const string Expiring = "quotations.project-quotation.expiring.v1";
}
