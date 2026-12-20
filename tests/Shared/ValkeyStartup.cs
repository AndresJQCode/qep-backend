using System.Globalization;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Qep.Tests.Shared;

/// <summary>
/// El arranque del Valkey de las pruebas, en un solo lugar (lo enlazan todos los <c>*.IntegrationTests</c> y
/// <c>Bootstrapper.UnitTests</c>). A veces el contenedor no quedaba listo y la clase entera caía con
/// <see cref="TimeoutException"/>: el 2026-12-02 se vio que la espera leía el log con el reloj de Docker atrasado (ver
/// <see cref="NewBuilder"/>). Queda la red de seguridad por si falla por otra causa: cada intento tiene su propio tope,
/// un intento fallido guarda el log antes de soltar el contenedor, se reintenta una vez con uno
/// nuevo, y si todo falla el log de cada intento viaja en el mensaje de la excepción. Listo no es sólo «el contenedor
/// arrancó»: después de arrancar, el puerto publicado tiene que responder un <c>PING</c> <b>desde el host</b>
/// (<see cref="WaitHostReadyAsync"/>), que es por donde conecta la prueba; un contenedor sano por dentro con el reenvío de
/// puertos roto (Docker Desktop en el Mac) se reemplaza antes de que corra la primera prueba.
/// </summary>
internal static class ValkeyStartup
{
    internal const string Image = "valkey/valkey:9.1.3-alpine";
    internal const int Port = 6379;

    /// <summary>Tope por intento. Un Valkey sano está listo en segundos; sin tope Testcontainers espera una hora.</summary>
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(75);

    /// <summary>El <c>valkey-cli ping</c> que corre dentro del contenedor: lo usan la espera de arranque y el diagnóstico.</summary>
    internal static readonly string[] InternalPingCommand = ["valkey-cli", "-p", Port.ToString(CultureInfo.InvariantCulture), "ping"];

    /// <summary>
    /// El constructor base: imagen, puerto aleatorio y la espera de listo. La espera es un <c>valkey-cli ping</c> dentro del
    /// contenedor y no el mensaje «Ready to accept connections» del log: con el reloj de Docker atrasado, la lectura de logs sale
    /// vacía y la espera nunca termina aunque Valkey escuche. El <c>valkey-cli</c> sin <c>-e</c> sale 0 ante una respuesta de error
    /// (<c>NOAUTH</c>/<c>NOPERM</c> con <c>user default off</c>), así que con ACL también prueba que escucha; sale 1 si no conecta
    /// (comprobado con ambas configuraciones). No se usa <c>Testcontainers.Redis</c> porque su espera es un <c>PING</c> sin
    /// usuario, que con <c>user default off</c> nunca responde. Esta espera sigue siendo la de dentro del contenedor: la de
    /// que el puerto publicado responda desde el host se suma después, en <see cref="WaitHostReadyAsync"/>.
    /// </summary>
    internal static ContainerBuilder NewBuilder() =>
        new ContainerBuilder(Image)
            .WithPortBinding(Port, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted(
                InternalPingCommand,
                wait => wait.WithTimeout(AttemptTimeout)));

    /// <summary>Arranca con reintento un contenedor que <paramref name="build"/> arma de nuevo en cada intento.</summary>
    internal static Task<IContainer> StartAsync(Func<ContainerBuilder> build, CancellationToken ct, int attempts = 2) =>
        StartAsync(
            create: () => build().Build(),
            start: (container, token) => container.StartAsync(token),
            ready: (container, token) =>
                WaitHostReadyAsync(container.Hostname, container.GetMappedPublicPort(Port), HostReadyTimeout, token),
            readLogs: async container =>
            {
                var (stdout, stderr) = await container.GetLogsAsync(ct: CancellationToken.None);
                return $"stdout:\n{stdout}\nstderr:\n{stderr}";
            },
            dispose: container => container.DisposeAsync(),
            attempts,
            ct);

    /// <summary>
    /// El núcleo, sin Docker, para probar el reintento y el volcado del log. El reporte de cada intento fallido sale por
    /// <paramref name="onFailedAttempt"/> apenas ocurre (por defecto <see cref="Console.Error"/>, que queda en la salida de la
    /// corrida): si un intento posterior tiene éxito, el reporte no se pierde, y es la única huella de un contenedor que se
    /// tuvo que reemplazar.
    /// </summary>
    internal static async Task<T> StartAsync<T>(
        Func<T> create,
        Func<T, CancellationToken, Task> start,
        Func<T, CancellationToken, Task> ready,
        Func<T, Task<string>> readLogs,
        Func<T, ValueTask> dispose,
        int attempts,
        CancellationToken ct,
        Action<string>? onFailedAttempt = null)
    {
        onFailedAttempt ??= Console.Error.WriteLine;
        var report = new StringBuilder();
        Exception? last = null;

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var container = create();
            try
            {
                await start(container, ct);
                await ready(container, ct);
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
                var attemptReport = new StringBuilder();
                attemptReport.AppendLine(CultureInfo.InvariantCulture, $"--- Intento {attempt} de {attempts}: {ex.GetType().Name}: {ex.Message}");
                try
                {
                    attemptReport.AppendLine(await readLogs(container));
                }
                catch (Exception logEx)
                {
                    attemptReport.AppendLine(CultureInfo.InvariantCulture, $"(no se pudo leer el log del contenedor: {logEx.Message})");
                }

                report.Append(attemptReport);
                onFailedAttempt($"El Valkey de prueba falló en un intento de arranque:\n{attemptReport}");

                await SafeDisposeAsync(container, dispose);
            }
        }

        throw new InvalidOperationException(
            $"El Valkey de prueba no quedó listo tras {attempts} intentos (tope de arranque por intento {AttemptTimeout.TotalSeconds:0} s, " +
            $"más {HostReadyTimeout.TotalSeconds:0} s para responder desde el host).\n{report}",
            last);
    }

    /// <summary>
    /// Tope de la espera de respuesta desde el host. Un reenvío de puertos sano responde en menos de un segundo, y 20 s
    /// aguantan una máquina cargada; si no responde, un contenedor nuevo sale más barato que seguir esperando.
    /// </summary>
    internal static readonly TimeSpan HostReadyTimeout = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan ProbeAttemptTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ProbePause = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Espera a que el puerto publicado responda <b>desde el host</b>, que es por donde conecta la prueba. Manda un <c>PING</c> por
    /// socket crudo y cuenta como listo cualquier respuesta RESP (<c>+PONG</c>, o un <c>-NOAUTH</c> con <c>user default off</c>):
    /// el mismo criterio que la espera interna con <c>valkey-cli</c>. Un connect TCP que funciona no prueba nada (hipótesis,
    /// conducta conocida de Docker Desktop que no se midió en este repo: acepta el connect en el host antes de llegar al
    /// contenedor); un connect rechazado, una conexión sin respuesta o un cierre
    /// sin datos se reintentan cada ~250 ms hasta <paramref name="timeout"/>. Si vence, lanza <see cref="TimeoutException"/> con
    /// el host, el puerto y el último error de la sonda.
    /// </summary>
    internal static async Task WaitHostReadyAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        var lastError = "sin intentos";

        while (true)
        {
            try
            {
                await ProbeOnceAsync(host, port, ct);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                lastError = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"El Valkey de prueba no respondió desde el host en {host}:{port.ToString(CultureInfo.InvariantCulture)} " +
                    $"tras {timeout.TotalSeconds:0.#} s. Último error de la sonda: {lastError}");
            }

            await Task.Delay(ProbePause, ct);
        }
    }

    private static async Task ProbeOnceAsync(string host, int port, CancellationToken ct)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attempt.CancelAfter(ProbeAttemptTimeout);

        using var client = new System.Net.Sockets.TcpClient();
        try
        {
            await client.ConnectAsync(host, port, attempt.Token);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes("PING\r\n"), attempt.Token);
            var first = new byte[1];
            var read = await stream.ReadAsync(first, attempt.Token);
            if (read == 0)
            {
                throw new IOException("la conexión se cerró sin responder");
            }

            if (first[0] is not ((byte)'+' or (byte)'-'))
            {
                throw new IOException($"respuesta que no es RESP (primer byte {first[0]})");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"sin respuesta en {ProbeAttemptTimeout.TotalSeconds:0.#} s");
        }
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
