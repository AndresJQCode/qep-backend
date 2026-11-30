namespace Modules.Customers.IntegrationTests;

/// <summary>
/// Un host y una base por clase de prueba, para las pruebas que no necesitan uno propio. El par sale del pool
/// (<see cref="CustomersTestPool"/>): la clase lo tiene prestado mientras corre y, al terminar, se limpia y vuelve al pool.
///
/// En este proyecto casi todas las pruebas escriben en el mismo tenant fijo (<see cref="CustomersApiHarness.TenantId"/>)
/// con los mismos datos por defecto (documento, clasificación «CLI», prefijos), y muchas cuentan o esperan una lista vacía:
/// compartir la base las haría chocar. Por eso sólo toman el host de la clase las que no dejan nada escrito que otra
/// pueda ver —un 403, un 404, un 422 que rechaza antes de guardar, una lectura del esquema o de la plantilla— y las que
/// escriben con ids propios y sólo miran sus filas. Se queda con un préstamo propio (<c>RentAsync</c>) toda prueba que crea
/// clientes o clasificaciones del tenant compartido, siembra el tenant o cuenta sobre la tabla entera; y con host propio
/// (<c>StartDatabaseAsync</c> + <c>new QepApiFactory</c>) la que pide otra configuración o dobles, espera un worker o migra.
/// </summary>
public sealed class SharedCustomersHost : IAsyncLifetime
{
    private PooledLease? _lease;

    internal CustomersApiHarness.TestDatabase Database =>
        _lease?.Database ?? throw new InvalidOperationException("The shared host has not been initialized.");

    internal CustomersApiHarness.QepApiFactory Factory =>
        _lease?.Factory ?? throw new InvalidOperationException("The shared host has not been initialized.");

    // Fuera del cupo de las pruebas: la clase tiene el par mientras corre, y si contara dejaria menos pares para sus pruebas.
    public async ValueTask InitializeAsync() => _lease = await CustomersTestPool.RentForClassAsync();

    public async ValueTask DisposeAsync()
    {
        if (_lease is not null)
        {
            await _lease.DisposeAsync();
        }
    }
}
