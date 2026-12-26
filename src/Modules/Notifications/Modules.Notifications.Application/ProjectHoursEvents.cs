namespace Modules.Notifications.Application;

/// <summary>
/// The event Projects writes to the outbox when the hours of a project cross a threshold (card 790). Notifications does not reference
/// Projects, so the name is kept here once, for the bell; a parity test in Bootstrapper compares it with the producer's copy.
/// </summary>
public static class ProjectHoursEvents
{
    public const string ThresholdReached = "projects.hours.threshold-reached.v1";
}
