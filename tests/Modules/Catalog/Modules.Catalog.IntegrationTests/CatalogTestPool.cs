global using PooledLease = Qep.Testing.PooledLease<Modules.Catalog.IntegrationTests.CatalogApiFactory>;
using System.Collections.Concurrent;
using Qep.Testing;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Catalog (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template_catalog</c> y un <see cref="CatalogApiFactory"/> sin workers), sus tenants
/// fijos y el cupo.
///
/// <para><b>Tenants fijos.</b> Casi todas las pruebas toman un tenant nuevo por prueba (<c>Guid.CreateVersion7()</c> en una
/// propiedad de instancia). Los que se repiten entre pruebas que pasan por el pool son los de <see cref="FixedTenants"/>.</para>
///
/// <para><b>Dobles.</b> <see cref="CatalogApiFactory"/> no trae dobles con estado (las fábricas con dobles —verificador de uso,
/// almacenamiento de exportaciones, contador de consultas— siguen con host propio), así que no hay nada que reiniciar al devolver
/// el par: <c>invalidateCaches</c> es <c>null</c>.</para>
/// </summary>
internal static class CatalogTestPool
{
    /// <summary>El tope de pares vivos para las pruebas, sin contar los que tienen prestados los fixtures de clase: el
    /// <c>MaxParallelThreads</c> del ensamblado (CatalogTestDatabase.cs).</summary>
    public const int Capacity = CatalogTestDatabase.MaxParallelThreads;

    /// <summary>Los tenants constantes que repiten las pruebas que pasan por el pool: el pool les sube la versión de acceso al
    /// limpiar, para que la caché de permisos no sirva lo resuelto en otro préstamo.</summary>
    public static readonly IReadOnlyList<Guid> FixedTenants =
    [
        ProductCategoryPersistenceTests.Tenant,
        ProductCategoryPersistenceTests.OtherTenant,
        Guid.Parse(ProductImageReleaseApiTests.TenantId),
        ProductStoreReadsTests.TenantId,
    ];

    // La base de cada par, por su cadena de conexión: lease.Database devuelve el mismo TestDatabase (marcado OwnedByPool) que
    // creó el par.
    private static readonly ConcurrentDictionary<string, CatalogTestDatabase.TestDatabase> Databases =
        new(StringComparer.Ordinal);

    private static readonly TestHostPool<CatalogApiFactory> Pool = new(
        CreatePairAsync,
        FixedTenants,
        invalidateCaches: null,
        Capacity,
        TimeSpan.FromMinutes(5));

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    /// <summary>El par de un fixture de clase (<see cref="SharedCatalogHost"/>), fuera del cupo de las pruebas.</summary>
    public static Task<PooledLease> RentForClassAsync() => Pool.RentForClassAsync();

    internal static CatalogTestDatabase.TestDatabase DatabaseOf(string connectionString) =>
        Databases.TryGetValue(connectionString, out var database)
            ? database
            : throw new InvalidOperationException("The connection string is not the one of a pooled pair.");

    private static async Task<(string ConnectionString, CatalogApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone acá (y su DisposeAsync no hace nada).
        var database = await CatalogTestDatabase.StartDatabaseAsync();
        database.OwnedByPool = true;
        var connectionString = database.GetConnectionString();
        Databases[connectionString] = database;
        return (connectionString, new CatalogApiFactory(connectionString, hostedServices: false));
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, como la usaban las pruebas con <c>StartDatabaseAsync</c>: el mismo tipo, para que sus
        /// ayudantes no cambien. No se borra al disponerla: es del pool.</summary>
        public CatalogTestDatabase.TestDatabase Database => CatalogTestPool.DatabaseOf(lease.ConnectionString);
    }
}
