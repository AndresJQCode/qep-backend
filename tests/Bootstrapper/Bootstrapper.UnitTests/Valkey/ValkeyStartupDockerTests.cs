using Qep.Tests.Shared;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// Un Valkey real que no escribe «Ready to accept connections» en stdout: <c>--logfile</c> manda el log a un archivo. Es lo que
/// pasa cuando el reloj de Docker va atrasado y la lectura de logs sale vacía. El servidor sí está listo, así que el arranque
/// tiene que darlo por bueno sin depender del log.
/// </summary>
public sealed class ValkeyStartupDockerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AValkeyThatListensWithoutLoggingToStdoutIsReady()
    {
        var container = await ValkeyStartup.StartAsync(
            () => ValkeyStartup.NewBuilder().WithCommand("valkey-server", "--logfile", "/tmp/valkey.log"),
            Ct,
            attempts: 1);

        try
        {
            var result = await container.ExecAsync(["valkey-cli", "-p", "6379", "ping"], Ct);

            Assert.Contains("PONG", result.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            await container.DisposeAsync();
        }
    }
}
