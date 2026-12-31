namespace Modules.Notifications.Application;

/// <summary>
/// The event Pos writes to the outbox when the kitchen marks an item ready (spec 982). Notifications does not reference Pos, so the name
/// is kept here once, for the push; a parity test in Bootstrapper compares it with the producer's copy.
/// </summary>
public static class RestaurantPushEvents
{
    public const string CheckItemReady = "pos.check-item.ready.v1";
}
