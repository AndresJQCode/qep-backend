global using PooledLease = Qep.Testing.PooledLease<Modules.Quotations.IntegrationTests.QuotationsApiHarness.QepApiFactory>;
using Bootstrapper.Seeding;
using Qep.Testing;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Quotations (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template_quotations</c> y un <see cref="QuotationsApiHarness.QepApiFactory"/> sin
/// workers), su tenant fijo, sus dobles y el cupo.
///
/// <para><b>Tenants fijos.</b> Las pruebas de este proyecto registran un tenant nuevo por prueba (<c>RegisterTenantAsync</c>), así
/// que sus ids no se repiten. El único que se repite es el de la carga de exportación (<see cref="ExportLoadSeeder.TenantId"/>,
/// <c>ExportLoadSeedTests</c>).</para>
///
/// <para><b>Dobles.</b> La fábrica trae sus dobles puestos (almacenamiento, PDF, WhatsApp, bucket público, interceptor del
/// outbox) y anotan lo que cada prueba hace con ellos. Al devolver el par se dejan como recién creados
/// (<see cref="QuotationsApiHarness.QepApiFactory.ResetTestDoubles"/>): sin eso, la prueba siguiente vería las llamadas de la
/// anterior o una falla que otra armó.</para>
/// </summary>
internal static class QuotationsTestPool
{
    /// <summary>El tope de pares vivos para las pruebas, sin contar los que tienen prestados los fixtures de clase: el
    /// <c>MaxParallelThreads</c> del ensamblado (QuotationsApiHarness.cs).</summary>
    public const int Capacity = QuotationsApiHarness.MaxParallelThreads;

    private static readonly TestHostPool<QuotationsApiHarness.QepApiFactory> Pool = new(
        CreatePairAsync,
        [ExportLoadSeeder.TenantId],
        invalidateCaches: factory =>
        {
            factory.ResetTestDoubles();
            return Task.CompletedTask;
        },
        Capacity,
        TimeSpan.FromMinutes(5));

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    /// <summary>El par de un fixture de clase (<see cref="SharedQuotationsHost"/>), fuera del cupo de las pruebas.</summary>
    public static Task<PooledLease> RentForClassAsync() => Pool.RentForClassAsync();

    private static async Task<(string ConnectionString, QuotationsApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone acá.
        var database = await QuotationsApiHarness.StartPooledDatabaseAsync();
        var connectionString = database.GetConnectionString();
        return (connectionString, new QuotationsApiHarness.QepApiFactory(connectionString, hostedServices: false));
    }
}

/// <summary>La base de un par prestado, con la forma de <see cref="QuotationsApiHarness.TestDatabase"/> que ya usan las pruebas
/// (<c>var database = lease.Database; … database.GetConnectionString()</c>). No se dispone: la base es del pool.</summary>
internal sealed record PooledDatabase(string ConnectionString)
{
    public string GetConnectionString() => ConnectionString;
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, como la usaban las pruebas con <c>StartDatabaseAsync</c>.</summary>
        public PooledDatabase Database => new(lease.ConnectionString);
    }
}
