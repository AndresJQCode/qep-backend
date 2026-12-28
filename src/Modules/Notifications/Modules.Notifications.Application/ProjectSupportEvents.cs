namespace Modules.Notifications.Application;

/// <summary>
/// The event Projects writes to the outbox when the support term of a closed project is about to end (card 806). Notifications does not
/// reference Projects, so the name is kept here once, for the bell; a parity test in Bootstrapper compares it with the producer's copy.
/// </summary>
public static class ProjectSupportEvents
{
    public const string Ending = "projects.support.ending.v1";
}
