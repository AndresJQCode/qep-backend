using Modules.Notifications.Application;
using Modules.Pos.Application.Restaurant;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 982: Pos escribe el plato listo en el outbox con <see cref="CheckItemEvents.ReadyEventName"/> y Notifications lo lee por nombre
/// con <see cref="RestaurantPushEvents.CheckItemReady"/>: son dos copias, porque ningún módulo referencia al otro. Si el nombre cambia en
/// una sola, el mesero deja de enterarse sin error en ningún lado. Este proyecto ve los dos módulos.
/// </summary>
public sealed class CheckItemReadyEventParityTests
{
    [Fact]
    public void BothCopiesAreTheNameInTheEventContract()
    {
        const string contract = "pos.check-item.ready.v1";

        Assert.Equal(contract, CheckItemEvents.ReadyEventName);
        Assert.Equal(contract, RestaurantPushEvents.CheckItemReady);
    }
}
