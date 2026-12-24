namespace Modules.Notifications.Application;

/// <summary>
/// The event Projects writes to the outbox when a timer reaches 8 hours running (spec 2026-12-20, slice 8). Notifications does not
/// reference Projects, so the name is kept here once, for the bell; a parity test in Bootstrapper compares it with the producer's copy.
/// </summary>
public static class ProjectTimerEvents
{
    public const string RunningLong = "projects.timer.running-long.v1";
}
