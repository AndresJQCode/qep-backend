using Microsoft.AspNetCore.Mvc.Testing;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Un host y una base por clase de prueba, en vez de uno por prueba. Arrancar el host es lo caro (migra o comprueba
/// los 24 módulos): con dieciséis pruebas en paralelo la máquina se iba en arranques. Mismo criterio que SharedQuotationsHost.
///
/// Las pruebas de una clase corren de a una, y las que lo usan toman un tenant propio por prueba (las constantes
/// <c>TenantId</c> de esas clases son propiedades de instancia con un id nuevo, y xUnit crea una instancia por
/// prueba), así que compartir el host no las mezcla. Se queda con host propio (<c>StartDatabaseAsync</c> +
/// <c>new QepApiFactory</c>) la prueba que pide otra configuración (reloj fijo, doble del verificador de uso) y las de migración
/// y semillas; con un préstamo propio (<c>RentAsync</c>), la que lee algo de toda la base (el outbox sin filtro de tenant,
/// conteos de una tabla entera) o escribe con el contenedor de servicios. La que lee por SQL filtrando por un id suyo (un
/// producto, una tasa, un archivo) sí comparte, con <see cref="Database"/>.
///
/// <para><b>Con la configuración por defecto</b> (<see cref="StartTestAsync()"/>) el par sale del pool
/// (<see cref="CatalogTestPool"/>): la clase lo tiene prestado mientras corre y, al terminar, se limpia y vuelve al pool. Como todo
/// par del pool, el host no corre <c>IHostedService</c>. <b>Con otra fábrica</b> (<see cref="StartTestAsync{TFactory}"/>, la
/// del contador de consultas de <c>ProductListVariantCostsApiTests</c>) la clase sigue con base y host propios, como antes: un
/// par del pool tiene un solo host.</para>
///
/// El par o la base se toman con la primera prueba que pide el host, no al crear el fixture: hasta ahí no se sabe cuál de las
/// dos formas usa la clase.
/// </summary>
public sealed class SharedCatalogHost : IAsyncLifetime
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PooledLease? _lease;
    private CatalogTestDatabase.TestDatabase? _database;
    private WebApplicationFactory<Program>? _factory;

    /// <summary>La base de la clase, para la prueba que la lee por SQL. Sólo filtrando por un id de esa prueba:
    /// las demás pruebas de la clase escriben en la misma base.</summary>
    internal CatalogTestDatabase.TestDatabase Database =>
        _lease?.Database
        ?? _database
        ?? throw new InvalidOperationException("The shared host has not been started: call StartTestAsync first.");

    /// <summary>El host de la clase con la configuración por defecto: un par del pool, prestado la primera vez.</summary>
    internal async Task<CatalogApiFactory> StartTestAsync()
    {
        await _gate.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (_factory is null)
            {
                // Fuera del cupo de las pruebas: la clase tiene el par mientras corre, y si contara dejaría menos pares para sus
                // pruebas.
                _lease = await CatalogTestPool.RentForClassAsync();
                _factory = _lease.Factory;
            }

            return _factory as CatalogApiFactory
                ?? throw new InvalidOperationException("This class already started its own host with another factory.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>El host de la clase con otra fábrica, creado con <paramref name="create"/> la primera vez sobre una base propia
    /// de la clase (no del pool).</summary>
    internal async Task<TFactory> StartTestAsync<TFactory>(Func<string, TFactory> create)
        where TFactory : WebApplicationFactory<Program>
    {
        ArgumentNullException.ThrowIfNull(create);
        await _gate.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (_factory is null)
            {
                _database = await CatalogTestDatabase.StartDatabaseAsync();
                _factory = create(_database.GetConnectionString());
            }

            return _factory as TFactory
                ?? throw new InvalidOperationException("This class already started its host with another factory.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_lease is not null)
        {
            // El host es del pool: no se dispone, se devuelve con el par.
            await _lease.DisposeAsync();
        }
        else
        {
            if (_factory is not null)
            {
                await _factory.DisposeAsync();
            }

            if (_database is not null)
            {
                await _database.DisposeAsync();
            }
        }

        _gate.Dispose();
    }
}
