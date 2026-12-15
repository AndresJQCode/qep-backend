using Modules.Notifications.Infrastructure.Messaging;

namespace Modules.Notifications.UnitTests;

/// <summary>El sondeo de los workers de correo es costo en reposo contra una base compartida: nadie espera un
/// correo de forma interactiva, así que el intervalo se fija alto y una prueba lo sostiene.</summary>
public sealed class OutboxDeliveryWorkerTests
{
    [Fact]
    public void PollsEveryFifteenSeconds() =>
        Assert.Equal(TimeSpan.FromSeconds(15), OutboxDeliveryWorker.PollInterval);

    // El lease del reclamo es la espera antes del reintento: crece con el intento (spec 2026-12-11, D-3).
    [Fact]
    public void TheClaimLeaseGrowsTwoFiveFifteenMinutes() =>
        Assert.Equal(
            [TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)],
            OutboxDeliveryWorker.Leases);

    [Fact]
    public void AMessageIsTriedFourTimesBeforeItIsCut() =>
        Assert.Equal(4, OutboxDeliveryWorker.MaxAttempts);
}
