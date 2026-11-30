using Docker.DotNet;
using DotNet.Testcontainers.Containers;

namespace Qep.Testing;

/// <summary>
/// Reintenta el arranque de un contenedor cuando Docker falla de forma pasajera. En esta maquina el contenedor recien creado a
/// veces «desaparece» mientras Testcontainers espera que este listo (<see cref="DockerContainerNotFoundException"/> en
/// <c>CheckReadinessAsync</c>, visto en Audit, Automations y Customers el 2026-11-30), o se detiene antes de estar listo
/// (<see cref="ContainerNotRunningException"/>). Cualquier otra falla se propaga en el primer intento: un error de configuracion
/// no se arregla reintentando.
///
/// Se compila en cada proyecto que declara <c>&lt;UsesTestHostPool&gt;true&lt;/UsesTestHostPool&gt;</c>
/// (<c>tests/Directory.Build.props</c>).
/// </summary>
internal static class DockerTransientRetry
{
    public const int Attempts = 3;

    /// <param name="attempt">Un intento completo: crea el contenedor, lo arranca y, si falla, lo dispone antes de lanzar.</param>
    /// <param name="backoff">La espera antes del intento n (2, 3…); por defecto 2 s por intento ya hecho.</param>
    public static async Task<T> RunAsync<T>(Func<Task<T>> attempt, Func<int, TimeSpan>? backoff = null)
    {
        for (var number = 1; ; number++)
        {
            try
            {
                return await attempt();
            }
            catch (Exception exception) when (number < Attempts && IsTransient(exception))
            {
                await Task.Delay((backoff ?? DefaultBackoff)(number + 1), CancellationToken.None);
            }
        }
    }

    public static bool IsTransient(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DockerContainerNotFoundException or ContainerNotRunningException)
            {
                return true;
            }

            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsTransient))
            {
                return true;
            }
        }

        return false;
    }

    private static TimeSpan DefaultBackoff(int nextAttempt) => TimeSpan.FromSeconds(2 * (nextAttempt - 1));
}
