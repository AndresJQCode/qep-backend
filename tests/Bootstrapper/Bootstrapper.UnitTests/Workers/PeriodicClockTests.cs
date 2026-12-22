using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.Extensions.DependencyInjection;

namespace Bootstrapper.UnitTests.Workers;

/// <summary>La hora de cada tick de los workers periódicos (tarjeta 594): <c>IClock</c> es scoped en esta aplicación, así que se lee en un
/// scope propio del tick, que se cierra antes de que corra el trabajo.</summary>
public sealed class PeriodicClockTests
{
    [Fact]
    public async Task EachTickReadsTheClockFromItsOwnScope()
    {
        var clocks = new List<ScopedClock>();
        await using var provider = new ServiceCollection()
            .AddScoped<IClock>(_ =>
            {
                var clock = new ScopedClock(new DateTimeOffset(2026, 12, 22, 8, clocks.Count, 0, TimeSpan.Zero));
                clocks.Add(clock);
                return clock;
            })
            .BuildServiceProvider();
        var received = new List<(DateTimeOffset Now, bool ItsScopeIsClosed)>();

        var tick = PeriodicClock.WithNow(
            provider.GetRequiredService<IServiceScopeFactory>(),
            (now, _) =>
            {
                received.Add((now, clocks[^1].Disposed));
                return Task.CompletedTask;
            });

        await tick(CancellationToken.None);
        await tick(CancellationToken.None);

        Assert.Equal(2, clocks.Count);
        Assert.NotSame(clocks[0], clocks[1]);
        Assert.Equal(
            [
                (new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero), true),
                (new DateTimeOffset(2026, 12, 22, 8, 1, 0, TimeSpan.Zero), true),
            ],
            received);
        Assert.All(clocks, clock => Assert.True(clock.Disposed));
    }

    private sealed class ScopedClock(DateTimeOffset now) : IClock, IDisposable
    {
        public bool Disposed { get; private set; }

        public DateTimeOffset UtcNow => now;

        public void Dispose() => Disposed = true;
    }
}
