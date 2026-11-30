global using PooledLease = Qep.Testing.PooledLease<Modules.Tenancy.IntegrationTests.TenancyApiFactory>;
using System.Collections.Concurrent;
using Qep.Testing;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Tenancy (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template_tenancy</c> y un <see cref="TenancyApiFactory"/> sin workers), sus tenants
/// fijos y el cupo.
///
/// <para><b>Tenants fijos.</b> Casi todas las pruebas registran un tenant nuevo o usan <c>Guid.CreateVersion7()</c>. Los que se
/// repiten entre pruebas que pasan por el pool son los de <see cref="FixedTenants"/>.</para>
///
/// <para><b>Dobles.</b> <see cref="TenancyApiFactory"/> no trae dobles con estado (la fábrica del logo, con su almacenamiento en
/// memoria, sigue con host propio), así que no hay nada que reiniciar al devolver el par: <c>invalidateCaches</c> es
/// <c>null</c>.</para>
///
/// <para><b>Limitadores.</b> Un host del pool atiende pruebas seguidas y en <c>TestServer</c> la IP es nula: las ventanas por IP
/// se comparten entre préstamos. Las pruebas que pasan por el pool sólo tocan la ventana <c>Public</c> (120 por minuto, el GET de
/// una invitación); ninguna llama un endpoint de credenciales (10 por minuto).</para>
/// </summary>
internal static class TenancyTestPool
{
    /// <summary>El tope de pares vivos para las pruebas, sin contar los que tienen prestados los fixtures de clase: el
    /// <c>MaxParallelThreads</c> del ensamblado (TenancyTestDatabase.cs).</summary>
    public const int Capacity = 16;

    /// <summary>Los tenants constantes que repiten las pruebas que pasan por el pool: el pool les sube la versión de acceso al
    /// limpiar, para que la caché de permisos no sirva lo resuelto en otro préstamo.</summary>
    public static readonly IReadOnlyList<Guid> FixedTenants =
    [
        // InvitationApiTests.TenantId y AuthSessionApiTests.SeededTenantId.
        Guid.Parse("01900000-0000-7000-8000-000000000001"),
        // MembershipLifecycleApiTests.OtherTenantId.
        Guid.Parse("01900000-0000-7000-8000-0000000000ff"),
        // RoleApiTests, el OtherTenant de la prueba de roles de otro tenant.
        Guid.Parse("01900000-0000-7000-8000-00000000a0ff"),
    ];

    // La base de cada par, por su cadena de conexión: lease.Database devuelve el mismo TestDatabase (marcado OwnedByPool) que
    // creó el par.
    private static readonly ConcurrentDictionary<string, TenancyTestDatabase.TestDatabase> Databases =
        new(StringComparer.Ordinal);

    private static readonly TestHostPool<TenancyApiFactory> Pool = new(
        CreatePairAsync,
        FixedTenants,
        invalidateCaches: null,
        Capacity,
        TimeSpan.FromMinutes(5));

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    /// <summary>El par de un fixture de clase (<see cref="SharedTenancyHost"/>), fuera del cupo de las pruebas.</summary>
    public static Task<PooledLease> RentForClassAsync() => Pool.RentForClassAsync();

    internal static TenancyTestDatabase.TestDatabase DatabaseOf(string connectionString) =>
        Databases.TryGetValue(connectionString, out var database)
            ? database
            : throw new InvalidOperationException("The connection string is not the one of a pooled pair.");

    private static async Task<(string ConnectionString, TenancyApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone acá (y su DisposeAsync no hace nada).
        var database = await TenancyTestDatabase.StartDatabaseAsync();
        database.OwnedByPool = true;
        var connectionString = database.GetConnectionString();
        Databases[connectionString] = database;
        return (connectionString, new TenancyApiFactory(connectionString, hostedServices: false));
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, como la usaban las pruebas con <c>StartDatabaseAsync</c>: el mismo tipo, para que sus
        /// ayudantes no cambien. No se borra al disponerla: es del pool.</summary>
        public TenancyTestDatabase.TestDatabase Database => TenancyTestPool.DatabaseOf(lease.ConnectionString);
    }
}
