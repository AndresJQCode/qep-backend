namespace Modules.Notifications.Application;

/// <summary>
/// The event Projects writes to the outbox when a milestone by date becomes due and its charge is created (spec 2026-12-22, card 641).
/// Notifications does not reference Projects, so the name is kept here once, for the bell; a parity test in Bootstrapper compares it with
/// the producer's copy.
/// </summary>
public static class ProjectMilestoneEvents
{
    public const string Due = "projects.milestone.due.v1";
}
