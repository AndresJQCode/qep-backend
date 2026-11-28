using Modules.Wms.Infrastructure.Messaging;

namespace Modules.Wms.UnitTests.Messaging;

/// <summary>Spec 2026-11-28 §1: la curva de reintentos del consumidor de inventario y su tope. Un evento que falla se reintenta con
/// esperas cada vez más largas y en el intento 10 se detiene; el 9 todavía vuelve.</summary>
public sealed class InventoryRetryCurveTests
{
    [Fact]
    public void TheCurveIsFiveSecondsThirtySecondsAndThenMinutesAndHours()
    {
        Assert.Equal(
            [
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(30),
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(15),
                TimeSpan.FromMinutes(30),
                TimeSpan.FromHours(1),
                TimeSpan.FromHours(2),
                TimeSpan.FromHours(4),
                TimeSpan.FromHours(8),
            ],
            InventoryRetryCurve.Delays);
    }

    [Fact]
    public void AttemptNineStillRetriesAndAttemptTenStops()
    {
        Assert.Equal(10, InventoryRetryCurve.MaxAttempts);
        Assert.False(InventoryRetryCurve.ShouldStop(9));
        Assert.Equal(TimeSpan.FromHours(8), InventoryRetryCurve.DelayAfter(9));
        Assert.True(InventoryRetryCurve.ShouldStop(10));
        Assert.Null(InventoryRetryCurve.DelayAfter(10));
    }

    [Fact]
    public void AnAttemptPastTheCapKeepsTheMessageStopped()
    {
        // Un intento 11 sólo existe si el registro de la detención no se pudo escribir y el reclamo venció: sigue siendo una detención.
        Assert.True(InventoryRetryCurve.ShouldStop(11));
        Assert.Null(InventoryRetryCurve.DelayAfter(11));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 30)]
    [InlineData(3, 300)]
    public void TheFirstFailuresKeepThePurchasesCurve(int attempt, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), InventoryRetryCurve.DelayAfter(attempt));
}
