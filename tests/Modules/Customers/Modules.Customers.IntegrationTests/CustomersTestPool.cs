global using PooledLease = Qep.Testing.PooledLease<Modules.Customers.IntegrationTests.CustomersApiHarness.QepApiFactory>;
using Qep.Testing;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Customers (spec 2026-11-29): la mecanica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahi esta la limpieza, la linea base y el inventario de caches); aca va solo lo de este
/// harness: el par (un clon de <c>qep_template_customers</c> y un <see cref="CustomersApiHarness.QepApiFactory"/> sin workers),
/// los tenants fijos (<see cref="CustomersApiHarness.TenantId"/> y <see cref="CustomersApiHarness.OtherTenantId"/>) y el cupo.
/// </summary>
internal static class CustomersTestPool
{
    /// <summary>El tope de pares vivos para las pruebas, sin contar los que tienen prestados los fixtures de clase: el
    /// <c>MaxParallelThreads</c> del ensamblado (CustomersApiHarness.cs).</summary>
    public const int Capacity = CustomersApiHarness.MaxParallelThreads;

    private static readonly TestHostPool<CustomersApiHarness.QepApiFactory> Pool = new(
        CreatePairAsync,
        [Guid.Parse(CustomersApiHarness.TenantId), Guid.Parse(CustomersApiHarness.OtherTenantId)],
        invalidateCaches: null,
        Capacity,
        TimeSpan.FromMinutes(5));

    /// <inheritdoc cref="TestHostPool{TFactory}.WaitLimit"/>
    internal static TimeSpan WaitLimit
    {
        get => Pool.WaitLimit;
        set => Pool.WaitLimit = value;
    }

    /// <inheritdoc cref="TestHostPool{TFactory}.CreatedPairs"/>
    internal static int CreatedPairs => Pool.CreatedPairs;

    /// <inheritdoc cref="TestHostPool{TFactory}.DiscardedPairs"/>
    internal static int DiscardedPairs => Pool.DiscardedPairs;

    /// <inheritdoc cref="TestHostPool{TFactory}.FailNextCleanupForTests"/>
    internal static void FailNextCleanupForTests() => Pool.FailNextCleanupForTests();

    /// <inheritdoc cref="TestHostPool{TFactory}.ExpectDiscardForTests"/>
    internal static void ExpectDiscardForTests() => Pool.ExpectDiscardForTests();

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    /// <summary>El par de un fixture de clase (<c>SharedCustomersHost</c>), fuera del cupo de las pruebas.</summary>
    public static Task<PooledLease> RentForClassAsync() => Pool.RentForClassAsync();

    private static async Task<(string ConnectionString, CustomersApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone aca.
        var database = await CustomersApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        return (connectionString, new CustomersApiHarness.QepApiFactory(connectionString, hostedServices: false));
    }
}

/// <summary>La base de un par prestado, con la forma de <see cref="CustomersApiHarness.TestDatabase"/> que ya usan las pruebas
/// (<c>var database = lease.Database; … database.GetConnectionString()</c>). No se dispone: la base es del pool.</summary>
internal sealed record PooledDatabase(string ConnectionString)
{
    public string GetConnectionString() => ConnectionString;
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, como la usaban las pruebas antes de que el pool pasara a <c>tests/Shared</c>.</summary>
        public PooledDatabase Database => new(lease.ConnectionString);
    }
}
