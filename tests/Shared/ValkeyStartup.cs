using System.Globalization;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Qep.Tests.Shared;

/// <summary>
/// El arranque del Valkey de las pruebas, en un solo lugar (lo enlazan todos los <c>*.IntegrationTests</c> y
/// <c>Bootstrapper.UnitTests</c>). A veces el contenedor no llega a «Ready to accept connections» y la clase entera cae con
/// <see cref="TimeoutException"/>; el log del contenedor no quedaba (Ryuk lo borra) y nunca se supo por qué. Por eso cada
/// intento tiene su propio tope, un intento fallido guarda el log antes de soltar el contenedor, se reintenta una vez con uno
/// nuevo, y si todo falla el log de cada intento viaja en el mensaje de la excepción.
/// </summary>
internal static class ValkeyStartup
{
    internal const string Image = "valkey/valkey:9.1.3-alpine";
    internal const int Port = 6379;

    /// <summary>Tope por intento. Un Valkey sano está listo en segundos; sin tope Testcontainers espera una hora.</summary>
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(75);

    /// <summary>
    /// El constructor base: imagen, puerto aleatorio y la espera del mensaje de listo. No se usa <c>Testcontainers.Redis</c>
    /// porque su espera es un <c>PING</c> sin usuario, que con <c>user default off</c> nunca responde.
    /// </summary>
    internal static ContainerBuilder NewBuilder() =>
        new ContainerBuilder(Image)
            .WithPortBinding(Port, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections", wait => wait.WithTimeout(AttemptTimeout)));

    /// <summary>Arranca con reintento un contenedor que <paramref name="build"/> arma de nuevo en cada intento.</summary>
    internal static Task<IContainer> StartAsync(Func<ContainerBuilder> build, CancellationToken ct, int attempts = 2) =>
        StartAsync(
            create: () => build().Build(),
            start: (container, token) => container.StartAsync(token),
            readLogs: async container =>
            {
                var (stdout, stderr) = await container.GetLogsAsync(ct: CancellationToken.None);
                return $"stdout:\n{stdout}\nstderr:\n{stderr}";
            },
            dispose: container => container.DisposeAsync(),
            attempts,
            ct);

    /// <summary>El núcleo, sin Docker, para probar el reintento y el volcado del log.</summary>
    internal static async Task<T> StartAsync<T>(
        Func<T> create,
        Func<T, CancellationToken, Task> start,
        Func<T, Task<string>> readLogs,
        Func<T, ValueTask> dispose,
        int attempts,
        CancellationToken ct)
    {
        var report = new StringBuilder();
        Exception? last = null;

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var container = create();
            try
            {
                await start(container, ct);
                return container;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await SafeDisposeAsync(container, dispose);
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                report.AppendLine(CultureInfo.InvariantCulture, $"--- Intento {attempt} de {attempts}: {ex.GetType().Name}: {ex.Message}");
                try
                {
                    report.AppendLine(await readLogs(container));
                }
                catch (Exception logEx)
                {
                    report.AppendLine(CultureInfo.InvariantCulture, $"(no se pudo leer el log del contenedor: {logEx.Message})");
                }

                await SafeDisposeAsync(container, dispose);
            }
        }

        throw new InvalidOperationException(
            $"El Valkey de prueba no arrancó tras {attempts} intentos (tope por intento {AttemptTimeout.TotalSeconds:0} s).\n{report}",
            last);
    }

    private static async Task SafeDisposeAsync<T>(T container, Func<T, ValueTask> dispose)
    {
        try
        {
            await dispose(container);
        }
        catch
        {
            // Soltar un contenedor que ya falló no debe tapar la causa original.
        }
    }
}
