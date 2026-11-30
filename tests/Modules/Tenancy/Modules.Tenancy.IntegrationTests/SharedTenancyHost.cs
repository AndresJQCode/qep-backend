namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Un host y una base por clase de prueba, en vez de uno por prueba. Arrancar el host es lo caro (comprueba las
/// migraciones de todos los módulos). Mismo criterio que <c>SharedQuotationsHost</c>: el par sale del pool
/// (<see cref="TenancyTestPool"/>), la clase lo tiene prestado mientras corre y, al terminar, se limpia y vuelve al pool. Como
/// todo par del pool, el host no corre <c>IHostedService</c>.
///
/// Las pruebas de una clase corren de a una y cada una trabaja sobre sus propios datos (registra su tenant o
/// usa ids nuevos), así que compartir el host no las mezcla. Se queda con host propio
/// (<c>StartDatabaseAsync</c> + <c>new …Factory</c>) la prueba que pide otra configuración (reloj fijo, auth
/// real, orígenes, operador, servicios sustitutos), la que espera un worker y las de migración y semillas; con un préstamo propio
/// (<c>RentAsync</c>), la que lee o cuenta algo de toda la base (SQL sin tenant, registro de tenants y usuarios globales).
///
/// La clase que usa otra fábrica (operador, stub de auth) usa <see cref="OwnTenancyHost"/>: un par del pool tiene un solo host.
/// </summary>
public sealed class SharedTenancyHost : IAsyncLifetime
{
    private PooledLease? _lease;

    internal TenancyTestDatabase.TestDatabase Database =>
        _lease?.Database ?? throw new InvalidOperationException("The shared host has not been initialized.");

    /// <summary>El host de la clase, el del par prestado.</summary>
    internal TenancyApiFactory Factory() =>
        _lease?.Factory ?? throw new InvalidOperationException("The shared host has not been initialized.");

    // Fuera del cupo de las pruebas: la clase tiene el par mientras corre, y si contara dejaría menos pares para sus pruebas.
    public async ValueTask InitializeAsync() => _lease = await TenancyTestPool.RentForClassAsync();

    public async ValueTask DisposeAsync()
    {
        if (_lease is not null)
        {
            // El host es del pool: no se dispone, se devuelve con el par.
            await _lease.DisposeAsync();
        }
    }
}
