using Qep.Testing;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// El cupo de hosts propios de Tenancy (<see cref="OwnHostSlots"/>), sin Docker. En la suite del 2026-11-30 Tenancy dio 16 rojas
/// de 443 en 33 min: 13 <c>TaskCanceledException</c> (el <c>HttpClient</c> vence a los 100 s) en pruebas de host propio que
/// arrancaban de a 16 a la vez, cada una con sus workers, y 3 ventanas de rate limit que se renovaban antes del 429.
/// </summary>
public sealed class OwnHostSlotsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NoMoreThanTheCapacityHoldASlotAtOnce()
    {
        var slots = new OwnHostSlots(2, TimeSpan.FromMinutes(1));
        using var first = await slots.AcquireAsync(Ct);
        var second = await slots.AcquireAsync(Ct);

        var third = slots.AcquireAsync(Ct);
        await Task.Delay(100, Ct);
        Assert.False(third.IsCompleted);
        Assert.Equal(2, slots.InUse);

        second.Dispose();
        using var granted = await third.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(2, slots.InUse);
    }

    // TestDatabase.DisposeAsync puede llamarse dos veces (un await using y un fixture): el cupo no puede crecer por eso.
    [Fact]
    public async Task DisposingASlotTwiceReleasesItOnce()
    {
        var slots = new OwnHostSlots(1, TimeSpan.FromMinutes(1));
        var slot = await slots.AcquireAsync(Ct);

        slot.Dispose();
        slot.Dispose();

        using var again = await slots.AcquireAsync(Ct);
        var another = slots.AcquireAsync(Ct);
        await Task.Delay(100, Ct);
        Assert.False(another.IsCompleted);
        Assert.Equal(1, slots.InUse);
    }

    // Un cupo que nunca vuelve (una prueba que no dispone su base) falla con el estado, no cuelga la corrida.
    [Fact]
    public async Task AWaitPastTheLimitFailsWithTheState()
    {
        var slots = new OwnHostSlots(1, TimeSpan.FromMilliseconds(50));
        using var held = await slots.AcquireAsync(Ct);

        var failure = await Assert.ThrowsAsync<TimeoutException>(() => slots.AcquireAsync(Ct));

        Assert.Contains("1 of 1", failure.Message, StringComparison.Ordinal);
    }
}
