using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Catalog.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using Membership = Modules.Tenancy.Domain.Membership;
using MembershipId = Modules.Tenancy.Domain.MembershipId;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Catalog corren solas (<see cref="CatalogTestPoolRunsAlone"/>): llenan el cupo y esperan ver el mismo
/// par en el préstamo siguiente, y con otras clases pidiendo pares a la vez eso dependería de lo que corra al lado. La mecánica
/// genérica (espera, descarte, línea base, triggers de inmutabilidad) la prueban <c>CustomersTestPoolTests</c>; acá va lo de este
/// harness: sus datos, sus secuencias, sus tenants fijos, su base prestada y su fixture de clase.
/// </summary>
[CollectionDefinition(nameof(CatalogTestPoolRunsAlone), DisableParallelization = true)]
public sealed class CatalogTestPoolRunsAlone;

[Collection(nameof(CatalogTestPoolRunsAlone))]
public sealed class CatalogTestPoolTests
{
    // 53300 en Shopify (2026-11-30): un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso
    // es un host propio por hilo más los pares del pool (hasta 4 cada uno: el host sin workers y la conexión de la prueba), y
    // tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await CatalogTestPool.RentAsync();
        const int PairConnections = 4;
        var worstCase = (CatalogTestDatabase.MaxParallelThreads * CatalogTestDatabase.OwnHostConnections) + (CatalogTestPool.Capacity * PairConnections);

        await using var connection = new Npgsql.NpgsqlConnection(lease.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", connection);
        var maxConnections = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(CatalogTestDatabase.MaxParallelThreads, CatalogTestPool.Capacity);
    }

    private const string SubjectId = "01900000-0000-7000-8000-000000000002";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALeaseDoesNotSeeTheProductsOfThePrevious()
    {
        string used;
        var tenantId = Guid.CreateVersion7().ToString();
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            using var client = CreateClient(lease.Factory, tenantId);
            var created = await client.PostAsJsonAsync(
                $"/api/v1/tenants/{tenantId}/catalog/products", ProductBodies.Create("Vela de soja", "VS-001"), Ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal(1L, await ScalarAsync(lease.ConnectionString, "SELECT count(*) FROM catalog.products"));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM catalog.products"));
        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM platform.outbox_messages"));
    }

    // Catalog no numera con secuencias propias, pero la plantilla trae las de todos los módulos: cada una tiene que volver a dar,
    // en el préstamo siguiente, el mismo primer valor.
    [Fact]
    public async Task ASecondLeaseStartsEverySequenceAgain()
    {
        Dictionary<string, long> first;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            first = await NextValuesAsync(lease.ConnectionString);
            await NextValuesAsync(lease.ConnectionString);
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.NotEmpty(first);
        Assert.Equal(first, await NextValuesAsync(next.ConnectionString));
    }

    // Los tenants fijos (los ids constantes que repiten ProductCategoryPersistenceTests, ProductImageReleaseApiTests y
    // ProductStoreReadsTests): el pool les sube la versión de acceso al limpiar. El primer préstamo resuelve con una membresía
    // admin; el segundo, sin membresía, tiene que resolver null y no lo que quedó en MemoryPermissionCache.
    [Fact]
    public async Task APermissionResolvedInOneLeaseIsNotServedToTheNext()
    {
        var subject = Guid.CreateVersion7();
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            foreach (var tenant in CatalogTestPool.FixedTenants)
            {
                await SeedTenantAsync(lease.Factory, tenant);
                await using (var scope = lease.Factory.Services.CreateAsyncScope())
                {
                    var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
                    tenancy.Memberships.Add(Membership.CreateActive(
                        MembershipId.New(), subject, new Modules.Tenancy.Domain.TenantId(tenant), ["admin"], "signup",
                        DateTimeOffset.UtcNow));
                    await tenancy.SaveChangesAsync(Ct);
                }

                Assert.NotEmpty(await ResolvePermissionsAsync(lease.Factory, subject, tenant) ?? []);
            }
        }

        await using var next = await RentTheSamePairAsync(used);
        foreach (var tenant in CatalogTestPool.FixedTenants)
        {
            await SeedTenantAsync(next.Factory, tenant);
            Assert.Null(await ResolvePermissionsAsync(next.Factory, subject, tenant));
        }
    }

    [Fact]
    public async Task APooledHostRunsNoHostedService()
    {
        await using var lease = await RentAsync();

        // Queda uno solo, el servidor web mismo: WebApplicationBuilder agrega GenericWebHostService al construir el host, después
        // de ConfigureTestServices, y sin el TestServer no arranca. Ningún worker de la aplicación.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
    }

    // Las pruebas que pasaron al pool siguen usando la base como antes (var database = lease.Database; helpers que reciben un
    // TestDatabase). Esa base es del pool: si una prueba o un fixture la dispone, no se borra y el par sigue sirviendo.
    [Fact]
    public async Task DisposingTheLeasedDatabaseLeavesThePairServing()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            Assert.Equal(lease.ConnectionString, lease.Database.GetConnectionString());
            await lease.Database.DisposeAsync();
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM catalog.products"));
    }

    // El host de una clase (SharedCatalogHost) sale del pool, fuera del cupo: con el cupo lleno de préstamos de pruebas, igual
    // recibe uno, y es un par del pool, sin workers.
    [Fact]
    public async Task TheSharedHostRentsOutsideTheCapacity()
    {
        var held = (await Task.WhenAll(Enumerable.Range(0, CatalogTestPool.Capacity).Select(_ => RentAsync()))).ToList();
        var sharedHost = new SharedCatalogHost();
        try
        {
            await sharedHost.InitializeAsync();
            var started = sharedHost.StartTestAsync();
            Assert.Same(started, await Task.WhenAny(started, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
            var factory = await started;

            Assert.DoesNotContain(held, lease => lease.ConnectionString == sharedHost.Database.GetConnectionString());
            Assert.Same(factory, await sharedHost.StartTestAsync());
            Assert.Equal(
                ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
                factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
        }
        finally
        {
            await sharedHost.DisposeAsync();
            foreach (var lease in held)
            {
                await lease.DisposeAsync();
            }
        }
    }

    // Un host del pool vive todo el ensamblado: un cliente que WebApplicationFactory guarda en su lista (_clients) no se suelta
    // hasta que el host se cierra. Las pruebas crean sus clientes con el ayudante de cada archivo, que usa CreateUntrackedClient.
    [Fact]
    public async Task ALeaseClientIsNotTrackedByTheFactory()
    {
        await using var lease = await RentAsync();
        var tracked = TrackedClients(lease.Factory);
        var before = tracked.Count;

        using (var client = lease.CreateClient())
        {
            (await client.GetAsync("/api/v1/departments", Ct)).Dispose();
        }

        var tenantId = Guid.CreateVersion7().ToString();
        using (var client = CreateClient(lease.Factory, tenantId))
        {
            (await client.GetAsync($"/api/v1/tenants/{tenantId}/catalog/products", Ct)).Dispose();
        }

        Assert.Equal(before, tracked.Count);
    }

    // Como el ayudante CreateClient de cada archivo de pruebas.
    private static HttpClient CreateClient(CatalogApiFactory factory, string tenantId)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        client.DefaultRequestHeaders.Add(
            "X-Permissions", string.Join(',', CatalogPermissions.ProductRead, CatalogPermissions.ProductManage));
        return client;
    }

    // Los libres se prestan en LIFO y estas pruebas corren solas: el siguiente préstamo es el mismo par, ya limpio. Si fuera otro,
    // la limpieza falló y el par se descartó, y la prueba no estaría mirando lo que dejó el anterior.
    private static async Task<PooledLease> RentTheSamePairAsync(string used)
    {
        var lease = await RentAsync();
        if (used != lease.ConnectionString)
        {
            await lease.DisposeAsync();
            Assert.Fail("The next lease got another pair: the cleanup of the previous one failed and the pair was discarded.");
        }

        return lease;
    }

    private static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<Dictionary<string, long>> NextValuesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var names = new List<string>();
        await using (var list = new NpgsqlCommand(
            "SELECT quote_ident(schemaname) || '.' || quote_ident(sequencename) FROM pg_sequences ORDER BY 1", connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                names.Add(reader.GetString(0));
            }
        }

        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            await using var next = new NpgsqlCommand($"SELECT nextval('{name.Replace("'", "''", StringComparison.Ordinal)}')", connection);
            values[name] = (long)(await next.ExecuteScalarAsync(Ct))!;
        }

        return values;
    }

    // El tenant con sus módulos, como lo deja el registro: sin fila en tenancy.tenants el servicio de permisos no resuelve nada.
    private static async Task SeedTenantAsync(CatalogApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(tenantId);
        var now = DateTimeOffset.UtcNow;
        tenancy.Tenants.Add(Modules.Tenancy.Domain.Tenant.Create(
            id, $"catalog-pool-{tenantId:N}", "Catalog Pool Tests", "es-CO", "America/Bogota", "yyyy-MM-dd",
            MembershipId.New(), now));
        await tenancy.SaveChangesAsync(Ct);
        foreach (var key in Modules.Tenancy.Domain.TenantModuleKeys.All)
        {
            await tenancy.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES ({id.Value}, {key.Value}, {now}, {Modules.Tenancy.Domain.TenantModuleSources.Seed})
                """,
                Ct);
        }
    }

    private static async Task<IReadOnlyCollection<string>?> ResolvePermissionsAsync(
        CatalogApiFactory factory, Guid subject, Guid tenant)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var authorization = scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IAuthorizationService>();
        return await authorization.ResolvePermissionsAsync(subject, tenant, Ct);
    }

    // La lista privada de WebApplicationFactory con los clientes que crea CreateClient: los dispone al cerrar el host.
    private static System.Collections.IList TrackedClients(CatalogApiFactory factory)
    {
        var field = typeof(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>).GetField(
            "_clients", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsAssignableFrom<System.Collections.IList>(field.GetValue(factory));
    }
}
