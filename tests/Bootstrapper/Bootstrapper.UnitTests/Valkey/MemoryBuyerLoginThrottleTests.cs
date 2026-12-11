using Bootstrapper.Valkey.RateLimiting;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// El contador de fallos del login del comprador en memoria del pod: ventana fija de 15 minutos desde el primer fallo, bloqueo con
/// 5 fallos y un tope de correos.
/// </summary>
public sealed class MemoryBuyerLoginThrottleTests
{
    private const string Email = "ana@correo.com";

    private static async Task FailAsync(MemoryBuyerLoginThrottle throttle, string email, int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await throttle.RecordFailureAsync(email, CancellationToken.None);
        }
    }

    [Fact]
    public async Task FourFailuresDoNotLockAndTheFifthDoes()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        await FailAsync(throttle, Email, 4);
        Assert.Null(await throttle.GetLockRemainingAsync(Email, CancellationToken.None));

        await FailAsync(throttle, Email, 1);
        Assert.Equal(TimeSpan.FromMinutes(15), await throttle.GetLockRemainingAsync(Email, CancellationToken.None));
    }

    [Fact]
    public async Task TheLockEndsWhenTheWindowExpires()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time);
        await FailAsync(throttle, Email, 5);

        time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(TimeSpan.FromMinutes(1), await throttle.GetLockRemainingAsync(Email, CancellationToken.None));

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await throttle.GetLockRemainingAsync(Email, CancellationToken.None));
        // La ventana nueva empieza de cero: un fallo suelto no vuelve a bloquear.
        await FailAsync(throttle, Email, 1);
        Assert.Null(await throttle.GetLockRemainingAsync(Email, CancellationToken.None));
    }

    [Fact]
    public async Task ClearingForgetsTheFailures()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());
        await FailAsync(throttle, Email, 5);

        await throttle.ClearAsync(Email, CancellationToken.None);

        Assert.Null(await throttle.GetLockRemainingAsync(Email, CancellationToken.None));
    }

    [Fact]
    public async Task EachEmailCountsApart()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        await FailAsync(throttle, Email, 5);

        Assert.Null(await throttle.GetLockRemainingAsync("otra@correo.com", CancellationToken.None));
    }

    [Fact]
    public async Task ItKeepsABoundedNumberOfEmails()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxEntries: 3);

        for (var index = 0; index < 10; index++)
        {
            await FailAsync(throttle, $"persona{index}@correo.com", 1);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(3, throttle.Count);
        // Las ventanas vencidas se barren primero.
        time.Advance(TimeSpan.FromMinutes(16));
        await FailAsync(throttle, "nueva@correo.com", 1);
        Assert.Equal(1, throttle.Count);
    }
}
