namespace Qep.Testing;

/// <summary>
/// Un tope de hosts propios vivos a la vez (el <c>OwnHostCapacity</c> de cada harness). Cada base propia toma un cupo al
/// crearse y lo suelta al borrarse, así que el cupo dura lo que dura el host que la prueba arma encima. Los pares del pool no lo
/// toman: su host no corre workers y lo acota el pool.
///
/// <para>Por qué: un host propio arranca sus ~64 <c>IHostedService</c> y los inicializadores de cada módulo, que llenan su pool de
/// Npgsql (45 a 47 conexiones medidas). Con 16 hilos eran hasta 16 arranques a la vez, que se comían la CPU: el 2026-11-30, 13
/// pruebas de Tenancy dieron <c>TaskCanceledException</c> (el <c>HttpClient</c> vence a los 100 s) y la corrida tardó 33 min.</para>
///
/// Se compila en cada proyecto que declara <c>&lt;UsesTestHostPool&gt;true&lt;/UsesTestHostPool&gt;</c>
/// (<c>tests/Directory.Build.props</c>).
/// </summary>
#pragma warning disable CA1001 // Vive en un campo estático del harness, todo el ensamblado: su SemaphoreSlim muere con el proceso.
internal sealed class OwnHostSlots(int capacity, TimeSpan waitLimit)
#pragma warning restore CA1001
{
    private readonly SemaphoreSlim _slots = new(capacity, capacity);

    /// <summary>Cuántos cupos están tomados ahora.</summary>
    public int InUse => capacity - _slots.CurrentCount;

    /// <summary>Espera un cupo, a lo sumo <paramref name="waitLimit"/> (la del constructor): un cupo que no vuelve (una base que
    /// nadie dispone) falla con el estado en vez de colgar la corrida. El cupo se suelta al disponer lo que devuelve, una sola
    /// vez aunque se disponga dos.</summary>
    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        if (!await _slots.WaitAsync(waitLimit, cancellationToken))
        {
            throw new TimeoutException(
                $"No own-host slot came back in {waitLimit.TotalSeconds:0} s ({InUse} of {capacity} in use): a test that never "
                + "disposes its own database holds a slot.");
        }

        return new Slot(_slots);
    }

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}
