using Bootstrapper.Valkey.RateLimiting;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// Los contadores de intentos del login del comprador en memoria del pod: el del par correo + IP (5 en 15 minutos) y el tope del
/// correo desde cualquier IP (50 en una hora), ventanas fijas desde el primer intento, en dos tablas acotadas que no expulsan bloqueos.
/// </summary>
public sealed class MemoryBuyerLoginThrottleTests
{
    private const string Email = "ana@correo.com";
    private const string Ip = "203.0.113.10";
    private const string OtherIp = "203.0.113.20";

    private int _visitors;

    // Una IP que ningún otro intento de la prueba usó.
    private string NewIp() => $"198.51.100.{++_visitors}";

    private static async Task<TimeSpan?> ReserveAsync(
        MemoryBuyerLoginThrottle throttle, string email, string ip = Ip, int times = 1)
    {
        TimeSpan? last = null;
        for (var attempt = 0; attempt < times; attempt++)
        {
            last = await throttle.TryReserveAttemptAsync(email, ip, CancellationToken.None);
        }

        return last;
    }

    // Cada intento desde una IP nueva: sólo gasta el tope del correo. Afirma que todos pasan.
    private async Task SpreadAsync(MemoryBuyerLoginThrottle throttle, string email, int attempts)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            Assert.Null(await ReserveAsync(throttle, email, NewIp()));
        }
    }

    [Fact]
    public async Task TheFirstFiveAttemptsFromOneVisitorPassAndTheSixthIsLocked()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        Assert.Null(await ReserveAsync(throttle, Email, times: 5));

        Assert.Equal(TimeSpan.FromMinutes(15), await ReserveAsync(throttle, Email));
    }

    [Fact]
    public async Task AnotherVisitorOfTheSameEmailIsNotLocked()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        await ReserveAsync(throttle, Email, Ip, times: 6);

        Assert.Null(await ReserveAsync(throttle, Email, OtherIp));
    }

    [Fact]
    public async Task TheVisitorLockEndsWhenItsWindowExpires()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time);
        await ReserveAsync(throttle, Email, times: 6);

        time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(TimeSpan.FromMinutes(1), await ReserveAsync(throttle, Email));

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await ReserveAsync(throttle, Email));
    }

    [Fact]
    public async Task TheEmailCapLocksEveryVisitorAfterFiftyAttempts()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());
        for (var visitor = 0; visitor < 10; visitor++)
        {
            Assert.Null(await ReserveAsync(throttle, Email, NewIp(), times: 5));
        }

        Assert.Equal(TimeSpan.FromHours(1), await ReserveAsync(throttle, Email, NewIp()));
    }

    [Fact]
    public async Task TheEmailLockEndsWhenItsHourExpires()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time);
        await SpreadAsync(throttle, Email, 50);

        time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(TimeSpan.FromMinutes(1), await ReserveAsync(throttle, Email, NewIp()));

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await ReserveAsync(throttle, Email, NewIp()));
    }

    [Fact]
    public async Task AttemptsRejectedByTheVisitorLockDoNotCountTowardsTheEmailCap()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        await ReserveAsync(throttle, Email, Ip, times: 100);

        Assert.Null(await ReserveAsync(throttle, Email, OtherIp, times: 5));
    }

    [Fact]
    public async Task ClearVisitorForgetsOnlyThatVisitor()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());
        await ReserveAsync(throttle, Email, Ip, times: 5);
        for (var visitor = 0; visitor < 8; visitor++)
        {
            Assert.Null(await ReserveAsync(throttle, Email, NewIp(), times: 5));
        }

        await throttle.ClearVisitorAsync(Email, Ip, CancellationToken.None);

        // La IP limpiada vuelve a pasar; los 45 intentos de antes siguen contando en el tope del correo.
        Assert.Null(await ReserveAsync(throttle, Email, Ip, times: 5));
        Assert.Equal(TimeSpan.FromHours(1), await ReserveAsync(throttle, Email, NewIp()));
    }

    [Fact]
    public async Task ClearAfterResetForgetsTheEmailCapAndThatVisitor()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());
        await ReserveAsync(throttle, Email, Ip, times: 5);
        await SpreadAsync(throttle, Email, 45);

        await throttle.ClearAfterResetAsync(Email, Ip, CancellationToken.None);

        Assert.Null(await ReserveAsync(throttle, Email, Ip));
        Assert.Null(await ReserveAsync(throttle, Email, NewIp()));
    }

    [Fact]
    public async Task EachEmailCountsApart()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        await ReserveAsync(throttle, Email, times: 6);

        Assert.Null(await ReserveAsync(throttle, "otra@correo.com"));
    }

    // De N peticiones concurrentes sólo el tope llega a verificar la contraseña: contar y decidir van bajo el mismo candado.
    [Fact]
    public async Task ConcurrentAttemptsFromOneVisitorNeverExceedTheLimit()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        var results = await Task.WhenAll(
            Enumerable.Range(0, 200).Select(_ => Task.Run(() => throttle.TryReserveAttemptAsync(Email, Ip, CancellationToken.None))));

        Assert.Equal(5, results.Count(result => result is null));
    }

    [Fact]
    public async Task ConcurrentAttemptsFromManyVisitorsNeverExceedTheEmailCap()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider());

        var results = await Task.WhenAll(
            Enumerable.Range(0, 200).Select(visitor => Task.Run(
                () => throttle.TryReserveAttemptAsync(Email, $"198.51.100.{visitor}", CancellationToken.None))));

        Assert.Equal(50, results.Count(result => result is null));
    }

    [Fact]
    public async Task AFullVisitorTableOfUnlockedEntriesEvictsTheOldestUnlockedOne()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxVisitorEntries: 3, maxEmailEntries: 10);
        foreach (var ip in new[] { "198.51.100.1", "198.51.100.2", "198.51.100.3" })
        {
            await ReserveAsync(throttle, Email, ip, times: 2);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Null(await ReserveAsync(throttle, Email, OtherIp));

        Assert.Equal(3, throttle.VisitorCount);
        // La primera IP tenía la ventana más antigua: salió y empieza de cero (5 intentos más sin bloqueo).
        Assert.Null(await ReserveAsync(throttle, Email, "198.51.100.1", times: 5));
        Assert.Equal(3, throttle.VisitorCount);
    }

    [Fact]
    public async Task ALockedVisitorEntryStaysLockedAfterManyNewVisitorsFillTheTable()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxVisitorEntries: 3, maxEmailEntries: 10);
        await ReserveAsync(throttle, Email, Ip, times: 5);
        time.Advance(TimeSpan.FromSeconds(1));

        // Un atacante con muchas IPs expulsa pares sin bloquear, nunca el bloqueado.
        await SpreadAsync(throttle, Email, 20);

        Assert.NotNull(await ReserveAsync(throttle, Email, Ip));
        Assert.Equal(3, throttle.VisitorCount);
    }

    // Llenar la tabla de pares no deja sin login a nadie, y tampoco abre la puerta: el tope del correo sigue rigiendo.
    [Fact]
    public async Task AVisitorTableFullOfLockedEntriesFallsBackToTheEmailCap()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider(), maxVisitorEntries: 2, maxEmailEntries: 10);
        await ReserveAsync(throttle, Email, Ip, times: 5);
        await ReserveAsync(throttle, Email, OtherIp, times: 5);

        await SpreadAsync(throttle, Email, 40);

        Assert.Equal(TimeSpan.FromHours(1), await ReserveAsync(throttle, Email, NewIp()));
        Assert.Equal(2, throttle.VisitorCount);
    }

    [Fact]
    public async Task AFullEmailTableOfUnlockedEntriesEvictsTheOldestUnlockedOne()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxVisitorEntries: 500, maxEmailEntries: 3);
        foreach (var email in new[] { "a@correo.com", "b@correo.com", "c@correo.com" })
        {
            await SpreadAsync(throttle, email, 49);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Null(await ReserveAsync(throttle, "nuevo@correo.com", NewIp()));

        Assert.Equal(3, throttle.EmailCount);
        // "a" tenía la ventana más antigua: salió y empieza de cero (sin salir, el segundo de estos sería el 51).
        await SpreadAsync(throttle, "a@correo.com", 2);
        Assert.Equal(3, throttle.EmailCount);
    }

    [Fact]
    public async Task ALockedEmailEntryStaysLockedAfterNewEmailsFillTheTable()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxVisitorEntries: 500, maxEmailEntries: 3);
        await SpreadAsync(throttle, Email, 50);
        time.Advance(TimeSpan.FromSeconds(1));

        for (var index = 0; index < 20; index++)
        {
            Assert.Null(await ReserveAsync(throttle, $"nuevo{index}@correo.com", NewIp()));
        }

        Assert.NotNull(await ReserveAsync(throttle, Email, NewIp()));
        Assert.Equal(3, throttle.EmailCount);
    }

    [Fact]
    public async Task AnEmailTableFullOfLockedEntriesRejectsWithAShortRetryAfter()
    {
        var throttle = new MemoryBuyerLoginThrottle(new ManualTimeProvider(), maxVisitorEntries: 500, maxEmailEntries: 2);
        await SpreadAsync(throttle, "a@correo.com", 50);
        await SpreadAsync(throttle, "b@correo.com", 50);

        Assert.Equal(MemoryBuyerLoginThrottle.FullTableRetryAfter, await ReserveAsync(throttle, "nuevo@correo.com", NewIp()));
        Assert.Equal(2, throttle.EmailCount);
    }

    [Fact]
    public async Task AFullTableSweepsExpiredWindowsBeforeRejecting()
    {
        var time = new ManualTimeProvider();
        var throttle = new MemoryBuyerLoginThrottle(time, maxVisitorEntries: 3, maxEmailEntries: 3);
        await ReserveAsync(throttle, "a@correo.com", times: 5);
        await ReserveAsync(throttle, "b@correo.com", times: 5);
        await ReserveAsync(throttle, "c@correo.com", times: 5);

        time.Advance(TimeSpan.FromMinutes(61));

        Assert.Null(await ReserveAsync(throttle, "nuevo@correo.com"));
        Assert.Equal(1, throttle.VisitorCount);
        Assert.Equal(1, throttle.EmailCount);
    }
}
