using System.Globalization;
using System.Text;

namespace Qep.Tests.Shared;

/// <summary>
/// El arranque con reintento de un contenedor de prueba, sin Docker y en un solo lugar: lo usan <c>ValkeyStartup</c> y el
/// Postgres de <c>Bootstrapper.UnitTests</c> (tarjeta 695). Un intento que falla guarda el log antes de soltar el contenedor (Ryuk
/// lo borra), se reintenta con uno nuevo y, si todos fallan, el log de cada intento viaja en el mensaje de la excepción.
/// </summary>
internal static class ContainerStartup
{
    /// <summary>
    /// El reporte de cada intento fallido sale por <paramref name="onFailedAttempt"/> apenas ocurre (por defecto
    /// <see cref="Console.Error"/>, que queda en la salida de la corrida): si un intento posterior tiene éxito, el reporte no se
    /// pierde, y es la única huella de un contenedor que se tuvo que reemplazar. <paramref name="subject"/> nombra el servidor en
    /// los mensajes y <paramref name="limits"/> dice los topes de cada intento.
    /// </summary>
    internal static async Task<T> StartAsync<T>(
        string subject,
        string limits,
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
                onFailedAttempt($"{subject} falló en un intento de arranque:\n{attemptReport}");

                await SafeDisposeAsync(container, dispose);
            }
        }

        throw new InvalidOperationException($"{subject} no quedó listo tras {attempts} intentos ({limits}).\n{report}", last);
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
