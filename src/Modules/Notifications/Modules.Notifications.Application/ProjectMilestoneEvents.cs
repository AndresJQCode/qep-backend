namespace Modules.Notifications.Application;

/// <summary>
/// The event Projects writes to the outbox when a milestone becomes chargeable without anyone marking it and its charge is created: a
/// milestone by date that is due (spec 2026-12-22, card 641) or one of a phase whose delivery is recorded (card 802). Notifications does
/// not reference Projects, so the name is kept here once, for the bell; a parity test in Bootstrapper compares it with the producer's
/// copy.
/// </summary>
public static class ProjectMilestoneEvents
{
    public const string Due = "projects.milestone.due.v1";
}
