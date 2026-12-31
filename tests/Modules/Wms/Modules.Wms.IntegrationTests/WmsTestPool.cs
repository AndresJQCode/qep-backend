global using PooledLease = Qep.Testing.PooledLease<Modules.Wms.IntegrationTests.WmsApiHarness.QepApiFactory>;
using System.Collections.Concurrent;
using Qep.Testing;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Wms (spec 2026-12-28): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>); acá va lo de este harness: el par (un clon de <c>qep_template_wms</c> y un host sin workers),
/// sus tenants fijos, el cupo y los lectores por préstamo (<see cref="WmsReaderDoubles"/>).
/// </summary>
internal static class WmsTestPool
{
    public const int Capacity = WmsTestDatabase.MaxParallelThreads;

    // La base de cada par, por su cadena de conexión: lease.Database devuelve el mismo TestDatabase que creó el par.
    private static readonly ConcurrentDictionary<string, TestDatabase> Databases = new(StringComparer.Ordinal);

    private static readonly TestHostPool<WmsApiHarness.QepApiFactory> Pool = new(
        CreatePairAsync,
        [Guid.Parse(WmsApiHarness.TenantId), Guid.Parse(WmsApiHarness.OtherTenantId)],
        invalidateCaches: factory =>
        {
            factory.Doubles.Reset();
            return Task.CompletedTask;
        },
        Capacity,
        TimeSpan.FromMinutes(5));

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    internal static TestDatabase DatabaseOf(string connectionString) =>
        Databases.TryGetValue(connectionString, out var database)
            ? database
            : throw new InvalidOperationException("The connection string is not the one of a pooled pair.");

    private static async Task<(string ConnectionString, WmsApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par.
        var database = await WmsTestDatabase.StartPooledDatabaseAsync();
        database.OwnedByPool = true;
        var connectionString = database.GetConnectionString();
        Databases[connectionString] = database;
        return (connectionString, new WmsApiHarness.QepApiFactory(connectionString, pooled: true));
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par. No se borra al disponerla: es del pool.</summary>
        public TestDatabase Database => WmsTestPool.DatabaseOf(lease.ConnectionString);
    }

    /// <summary>Para <c>var (database, factory) = lease;</c>: el cuerpo de la prueba queda como con <c>OpenAsync</c>.</summary>
    public static void Deconstruct(this PooledLease lease, out TestDatabase database, out WmsApiHarness.QepApiFactory factory)
    {
        database = lease.Database;
        factory = lease.Factory;
    }
}
