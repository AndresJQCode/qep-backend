using Modules.Notifications.Infrastructure.Push;
using Npgsql;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-11-28 §4.5: dos registros simultáneos con el mismo token en instalaciones distintas chocan con
/// <c>UX_push_devices_token</c>; se discrimina por nombre de índice y no por el solo 23505.</summary>
public sealed class PushDeviceTokenCollisionTests
{
    private static PostgresException Violation(string sqlState, string constraint) =>
        new("duplicate key", "ERROR", "ERROR", sqlState, constraintName: constraint);

    [Fact]
    public void TheTokenIndexIsACollisionToRetry() =>
        Assert.True(PushDeviceRepository.IsTokenCollision(Violation("23505", "UX_push_devices_token")));

    [Fact]
    public void AWrappedTokenViolationIsStillACollision() =>
        Assert.True(PushDeviceRepository.IsTokenCollision(
            new InvalidOperationException("wrapped", Violation("23505", "UX_push_devices_token"))));

    [Theory]
    [InlineData("23505", "UX_push_devices_installation")]
    [InlineData("23514", "UX_push_devices_token")]
    [InlineData("23505", "IX_other")]
    public void AnythingElseIsNotRetried(string sqlState, string constraint) =>
        Assert.False(PushDeviceRepository.IsTokenCollision(Violation(sqlState, constraint)));

    [Fact]
    public void AnUnrelatedExceptionIsNotRetried() =>
        Assert.False(PushDeviceRepository.IsTokenCollision(new InvalidOperationException("boom")));
}
