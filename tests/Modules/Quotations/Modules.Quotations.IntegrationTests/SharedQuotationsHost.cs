namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Un host y una base por clase de prueba, en vez de uno por prueba. Arrancar el host es lo caro (migra 24
/// módulos): con dieciséis pruebas en paralelo la máquina se iba en arranques. El par sale del pool
/// (<see cref="QuotationsTestPool"/>): la clase lo tiene prestado mientras corre y, al terminar, se limpia y vuelve al pool. Como
/// todo par del pool, el host no corre <c>IHostedService</c>.
///
/// Las pruebas de una clase corren de a una, y casi todas registran su propio tenant, así que compartir el host
/// no las mezcla. Se queda con host propio (<c>StartDatabaseAsync</c> + <c>new QepApiFactory</c>) la prueba que
/// pide otra configuración (reloj fijo, worker de exportaciones, enlaces públicos) o espera un worker; con un préstamo propio
/// (<c>RentAsync</c>), la que mira un doble que anota llamadas (PDF, WhatsApp, bucket público, interceptor de fallas) o lee o
/// reclama algo de toda la base (la cola de exportaciones, conteos, SQL sin tenant); y con base vacía, las de migración y semillas.
///
/// <see cref="QuotationsApiHarness.OutboxMessagesAsync"/> descarta los eventos que ya estaban cuando empezó la
/// prueba (<see cref="StartTestAsync"/>), para que vea los mismos que con una base propia.
/// </summary>
public sealed class SharedQuotationsHost : IAsyncLifetime
{
    private PooledLease? _lease;

    internal PooledDatabase Database =>
        _lease?.Database ?? throw new InvalidOperationException("The shared host has not been initialized.");

    /// <summary>El host de la clase, con el outbox marcado en el punto de partida de esta prueba.</summary>
    internal async Task<QuotationsApiHarness.QepApiFactory> StartTestAsync()
    {
        var factory = _lease?.Factory ?? throw new InvalidOperationException("The shared host has not been initialized.");
        factory.OutboxBaseline = null;
        factory.OutboxBaseline = await QuotationsApiHarness.OutboxIdsAsync(factory);
        return factory;
    }

    // Fuera del cupo de las pruebas: la clase tiene el par mientras corre, y si contara dejaría menos pares para sus pruebas.
    public async ValueTask InitializeAsync() => _lease = await QuotationsTestPool.RentForClassAsync();

    public async ValueTask DisposeAsync()
    {
        if (_lease is not null)
        {
            await _lease.DisposeAsync();
        }
    }
}
