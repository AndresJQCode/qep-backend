using Xunit.Sdk;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// El núcleo de <see cref="ValkeyTestServer.WaitConnectedAsync(Func{bool}, Func{Task{string}}, TimeSpan, CancellationToken)"/>,
/// sin Docker: si no conecta, la falla lleva el diagnóstico; si conecta, no se diagnostica nada.
/// </summary>
public sealed class ValkeyTestServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task WhenItConnectsItReturnsWithoutDiagnosing()
    {
        var probes = 0;
        var diagnosed = false;

        await ValkeyTestServer.WaitConnectedAsync(
            isConnected: () => ++probes >= 3,
            diagnose: () =>
            {
                diagnosed = true;
                return Task.FromResult("no debería llamarse");
            },
            ConnectTimeout,
            Ct);

        Assert.False(diagnosed);
    }

    [Fact]
    public async Task WhenItNeverConnectsTheFailureCarriesTheDiagnosis()
    {
        var ex = await Assert.ThrowsAnyAsync<XunitException>(() => ValkeyTestServer.WaitConnectedAsync(
            isConnected: () => false,
            diagnose: () => Task.FromResult("estado: Exited (137)"),
            ConnectTimeout,
            Ct));

        Assert.Contains("no conectó", ex.Message, StringComparison.Ordinal);
        Assert.Contains("estado: Exited (137)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenTheDiagnosisThrowsTheFailureStillSaysItDidNotConnect()
    {
        var ex = await Assert.ThrowsAnyAsync<XunitException>(() => ValkeyTestServer.WaitConnectedAsync(
            isConnected: () => false,
            diagnose: () => throw new IOException("docker no responde"),
            ConnectTimeout,
            Ct));

        Assert.Contains("no conectó", ex.Message, StringComparison.Ordinal);
        Assert.Contains("no se pudo diagnosticar: docker no responde", ex.Message, StringComparison.Ordinal);
    }
}
