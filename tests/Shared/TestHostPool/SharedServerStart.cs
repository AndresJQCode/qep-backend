using System.Runtime.ExceptionServices;

namespace Qep.Testing;

/// <summary>
/// El arranque del Postgres compartido de un harness (contenedor y plantilla), una sola vez por ensamblado. Reemplaza al
/// <c>Lazy&lt;Task&gt;</c> de antes, que guardaba cualquier falla: una falla pasajera de Docker tumbaba la corrida entera (Customers,
/// 571 de 572 rojas en un minuto, 2026-11-30). Sin guardar nada, el problema era el contrario: una falla que no es pasajera (una
/// migracion rota, un validador que falla al arrancar) se repetia en cada prueba, de a una, y Messaging pasaba de fallar en un
/// minuto a horas de fallas en fila.
///
/// <para>Reglas: el servidor arrancado se guarda. Una falla que no es pasajera de Docker
/// (<see cref="DockerTransientRetry.IsTransient"/>) se guarda y se relanza, la misma excepcion, a cada prueba que llega despues,
/// sin volver a arrancar. El arranque ya reintenta los transitorios (<see cref="DockerTransientRetry.RunAsync{T}"/>); uno que igual
/// se escapa deja un arranque mas, el de la prueba siguiente, y si ese tambien falla, se guarda
/// (<see cref="FailedStartsTolerated"/>).</para>
///
/// Se compila en cada proyecto que declara <c>&lt;UsesTestHostPool&gt;true&lt;/UsesTestHostPool&gt;</c>
/// (<c>tests/Directory.Build.props</c>).
/// </summary>
/// <typeparam name="TServer">Lo que el harness guarda del servidor (el contenedor, o su propio registro).</typeparam>
/// <param name="start">Un arranque completo: contenedor (con <see cref="DockerTransientRetry"/>) y plantilla. Si falla con el
/// contenedor arriba, lo dispone antes de lanzar.</param>
#pragma warning disable CA1001 // Vive en un campo estatico del harness, todo el ensamblado: su SemaphoreSlim muere con el proceso.
internal sealed class SharedServerStart<TServer>(Func<Task<TServer>> start)
#pragma warning restore CA1001
    where TServer : class
{
    /// <summary>Cuantos arranques fallidos por transitorios de Docker se aceptan antes de guardar la falla.</summary>
    public const int FailedStartsTolerated = 2;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private TServer? _server;
    private ExceptionDispatchInfo? _failure;
    private int _failedStarts;

    /// <summary>El servidor arrancado, o la falla guardada. Sin el token de una prueba: el servidor es de todas, y cancelar la
    /// primera no puede dejar a las demas sin base.</summary>
    public async Task<TServer> GetAsync()
    {
        if (Volatile.Read(ref _server) is { } started)
        {
            return started;
        }

        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            if (_server is { } server)
            {
                return server;
            }

            _failure?.Throw();
            try
            {
                server = await start();
            }
            catch (Exception exception)
                when (!DockerTransientRetry.IsTransient(exception) || ++_failedStarts >= FailedStartsTolerated)
            {
                _failure = ExceptionDispatchInfo.Capture(exception);
                throw;
            }

            Volatile.Write(ref _server, server);
            return server;
        }
        finally
        {
            _gate.Release();
        }
    }
}
