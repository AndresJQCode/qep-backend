using Bootstrapper.Valkey.RateLimiting;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// El contador de intentos del login del comprador en memoria del pod: ventana fija de 15 minutos desde el primer intento, los
/// primeros 5 pasan y el resto queda bloqueado hasta que la ventana vence; tabla acotada que falla cerrada.
/// </summary>
public sealed class MemoryBuyerLoginThrottleTests
{
    private const string Email = "ana@correo.com";

    private static async Task<TimeSpan?> ReserveAsync(MemoryBuyerLoginThrottle throttle, string email, int times = 1)
    {
        TimeSpan? last = null;
        for (var attempt = 0; attempt < times; attempt++)
        {
            last = await throttle.TryReserveAttemptAsync(email, "203.0.113.10", CancellationToken.None);
        }

        return last;
    }

    [Fact]
    public async Task TheFirstFiveAttemptsPassAndTheSixthIsLocked()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        Assert.Null(await ReserveAsync(throttle, Email, 5));

        Assert.Equal(TimeSpan.FromMinutes(15), await ReserveAsync(throttle, Email));
    }

    [Fact]
    public async Task TheLockEndsWhenTheWindowExpires()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time);
        await ReserveAsync(throttle, Email, 6);

        time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(TimeSpan.FromMinutes(1), await ReserveAsync(throttle, Email));

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await ReserveAsync(throttle, Email));
    }

    [Fact]
    public async Task ClearingForgetsTheAttempts()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());
        await ReserveAsync(throttle, Email, 6);

        await throttle.ClearVisitorAsync(Email, "203.0.113.10", CancellationToken.None);

        Assert.Null(await ReserveAsync(throttle, Email));
    }

    [Fact]
    public async Task EachEmailCountsApart()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        await ReserveAsync(throttle, Email, 6);

        Assert.Null(await ReserveAsync(throttle, "otra@correo.com"));
    }

    // De N peticiones concurrentes sólo el tope llega a verificar la contraseña: contar y decidir van bajo el mismo candado.
    [Fact]
    public async Task ConcurrentAttemptsNeverExceedTheLimit()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        var results = await Task.WhenAll(
            Enumerable.Range(0, 200).Select(_ => Task.Run(() => throttle.TryReserveAttemptAsync(Email, "203.0.113.10", CancellationToken.None))));

        Assert.Equal(5, results.Count(result => result is null));
    }

    [Fact]
    public async Task AFullTableOfUnlockedEntriesAdmitsANewEmailAndEvictsTheOldestUnlockedOne()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxEntries: 3);
        foreach (var email in new[] { "a@correo.com", "b@correo.com", "c@correo.com" })
        {
            await ReserveAsync(throttle, email, 2);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Null(await ReserveAsync(throttle, "nuevo@correo.com"));

        Assert.Equal(3, throttle.Count);
        // "a" tenía la ventana más antigua: salió y empieza de cero (5 intentos más sin bloqueo); "c" sigue contando.
        Assert.Null(await ReserveAsync(throttle, "a@correo.com", 5));
        Assert.Equal(3, throttle.Count);
    }

    [Fact]
    public async Task ALockedEntryStaysLockedAfterNewEmailsFillTheTable()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxEntries: 3);
        await ReserveAsync(throttle, Email, 5);
        time.Advance(TimeSpan.FromSeconds(1));

        // Un atacante con muchos correos nuevos expulsa entradas sin bloquear, nunca la bloqueada.
        for (var index = 0; index < 20; index++)
        {
            Assert.Null(await ReserveAsync(throttle, $"nuevo{index}@correo.com"));
        }

        Assert.NotNull(await ReserveAsync(throttle, Email));
        Assert.Equal(3, throttle.Count);
    }

    [Fact]
    public async Task ATableFullOfLockedEntriesRejectsANewEmailWithAShortRetryAfter()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider(), maxEntries: 2);
        await ReserveAsync(throttle, "a@correo.com", 5);
        await ReserveAsync(throttle, "b@correo.com", 5);

        Assert.Equal(MemoryBuyerLoginThrottle.FullTableRetryAfter, await ReserveAsync(throttle, "nuevo@correo.com"));
        Assert.Equal(2, throttle.Count);
    }

    [Fact]
    public async Task AFullTableSweepsExpiredWindowsBeforeRejecting()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxEntries: 3);
        await ReserveAsync(throttle, "a@correo.com");
        await ReserveAsync(throttle, "b@correo.com");
        await ReserveAsync(throttle, "c@correo.com");

        time.Advance(TimeSpan.FromMinutes(16));

        Assert.Null(await ReserveAsync(throttle, "nuevo@correo.com"));
        Assert.Equal(1, throttle.Count);
    }
}
