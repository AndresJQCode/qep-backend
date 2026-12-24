namespace Modules.Notifications.Application;

/// <summary>
/// The event Projects writes to the outbox when the draft of a monthly billing cut is ready (spec 2026-12-23, card 653). Notifications does
/// not reference Projects, so the name is kept here once, for the bell; a parity test in Bootstrapper compares it with the producer's copy.
/// </summary>
public static class ProjectCutEvents
{
    public const string Ready = "projects.billing-cut.ready.v1";
}
