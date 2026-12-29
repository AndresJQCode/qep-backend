using System.Runtime.CompilerServices;
using Bootstrapper.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Quotations.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using Membership = Modules.Tenancy.Domain.Membership;
using MembershipId = Modules.Tenancy.Domain.MembershipId;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Quotations corren solas (<see cref="QuotationsTestPoolRunsAlone"/>): llenan el cupo y esperan ver el
/// mismo par en el préstamo siguiente, y con otras clases pidiendo pares a la vez eso dependería de lo que corra al lado. La
/// mecánica genérica (espera, descarte, línea base, triggers de inmutabilidad) la prueban <c>CustomersTestPoolTests</c>; acá va
/// lo de este harness: sus datos, sus secuencias, su tenant fijo, sus dobles y su fixture de clase.
/// </summary>
[CollectionDefinition(nameof(QuotationsTestPoolRunsAlone), DisableParallelization = true)]
public sealed class QuotationsTestPoolRunsAlone;

[Collection(nameof(QuotationsTestPoolRunsAlone))]
public sealed class QuotationsTestPoolTests
{
    // 53300 en Shopify (2026-11-30): un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso
    // es un host propio por hilo más los pares del pool (hasta 4 cada uno: el host sin workers y la conexión de la prueba), y
    // tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await QuotationsTestPool.RentAsync();
        const int PairConnections = 4;
        var worstCase = (QuotationsApiHarness.MaxParallelThreads * QuotationsApiHarness.OwnHostConnections) + (QuotationsTestPool.Capacity * PairConnections);

        await using var connection = new Npgsql.NpgsqlConnection(lease.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", connection);
        var maxConnections = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(QuotationsApiHarness.MaxParallelThreads, QuotationsTestPool.Capacity);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALeaseDoesNotSeeTheQuotationsOfThePrevious()
    {
        string used;
        Guid tenantId;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var registered = await RegisterTenantAsync(lease.Factory, ManagerPermissions);
            tenantId = registered.TenantId;
            using var client = registered.Client;
            var clientId = await CreateActiveCustomerAsync(client, tenantId);
            await CreateQuotationAsync(client, tenantId, clientId);
            Assert.Equal(1L, await ScalarAsync(lease.ConnectionString, "SELECT count(*) FROM quotations.quotations"));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM quotations.quotations"));
        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, $"SELECT count(*) FROM tenancy.tenants WHERE id = '{tenantId}'"));
    }

    // Quotations no tiene secuencias propias (numera con tablas de contadores, que la limpieza vacía), pero la plantilla trae las
    // de todos los módulos: cada una tiene que volver a dar, en el préstamo siguiente, el mismo primer valor.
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

    // El tenant de la carga de exportación (ExportLoadSeeder.TenantId) es el único id fijo que repiten las pruebas de este
    // proyecto: el pool le sube la versión de acceso al limpiar. El primer préstamo resuelve con una membresía admin; el
    // segundo, sin membresía, tiene que resolver null y no lo que quedó en MemoryPermissionCache.
    [Fact]
    public async Task APermissionResolvedInOneLeaseIsNotServedToTheNext()
    {
        var subject = Guid.CreateVersion7();
        var tenant = ExportLoadSeeder.TenantId;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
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

        await using var next = await RentTheSamePairAsync(used);
        await SeedTenantAsync(next.Factory, tenant);

        Assert.Null(await ResolvePermissionsAsync(next.Factory, subject, tenant));
    }

    // Con el cupo de hosts propios lleno, la siguiente base propia espera a que se disponga una, y los pares del pool siguen
    // saliendo: su host no corre workers y no toma cupo (tarjeta 922). Una de las cuatro es vacía: <c>StartEmptyDatabaseAsync</c> también toma cupo.
    [Fact]
    public async Task AnOwnDatabaseWaitsForASlotAndALeaseDoesNot()
    {
        var held = new List<TestDatabase>();
        Task<TestDatabase>? next = null;
        Task<PooledLease>? lease = null;
        try
        {
            for (var taken = 1; taken < QuotationsApiHarness.OwnHostCapacity; taken++)
            {
                held.Add(await StartDatabaseAsync());
            }

            held.Add(await StartEmptyDatabaseAsync());

            next = StartDatabaseAsync();
            lease = RentAsync();

            Assert.Same(lease, await Task.WhenAny(lease, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
            // Sin el cupo, el clon sale en menos de un segundo; con él no sale nunca mientras las cuatro sigan vivas, así que el
            // plazo no puede poner la prueba en rojo por una máquina lenta.
            Assert.NotSame(next, await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(10), Ct)));

            await held[0].DisposeAsync();

            Assert.Same(next, await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
        }
        finally
        {
            foreach (var database in held)
            {
                await database.DisposeAsync();
            }

            if (next is not null)
            {
                await (await next).DisposeAsync();
            }

            if (lease is not null)
            {
                await (await lease).DisposeAsync();
            }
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

    // El host de una clase (SharedQuotationsHost) sale del pool, fuera del cupo: con el cupo lleno de préstamos de pruebas, igual
    // recibe uno, y es un par del pool, sin workers.
    [Fact]
    public async Task TheSharedHostRentsOutsideTheCapacity()
    {
        var held = (await Task.WhenAll(Enumerable.Range(0, QuotationsTestPool.Capacity).Select(_ => RentAsync()))).ToList();
        var sharedHost = new SharedQuotationsHost();
        try
        {
            var initialized = sharedHost.InitializeAsync().AsTask();
            Assert.Same(initialized, await Task.WhenAny(initialized, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
            await initialized;

            Assert.DoesNotContain(held, lease => lease.ConnectionString == sharedHost.Database.GetConnectionString());
            var factory = await sharedHost.StartTestAsync();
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

    // Los dobles del harness viven en la fábrica (QepApiFactory) y la fábrica vive todo el ensamblado: lo que una prueba arma o
    // anota en uno no puede llegarle a la siguiente que reciba el mismo par.
    [Fact]
    public async Task TheTestDoublesOfOneLeaseStartCleanInTheNext()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var factory = lease.Factory;
            factory.WhatsAppChannels.Channels.Clear();
            factory.WhatsAppChannels.Channels.Add(RecordingWhatsAppChannelDirectory.Meta);
            await factory.WhatsAppChannels.ListAvailableAsync(Guid.CreateVersion7(), WhatsAppDocument.Order, Ct);
            await factory.WhatsAppSender.SendInvoiceAsync(
                RecordingWhatsAppChannelDirectory.Default,
                new WhatsAppInvoiceMessage("3109352187", "Verde Esencial", "FV-1", 1m, "COP", null, NumberFormat: "es-CO"),
                Ct);
            factory.WhatsAppSender.Failure = new InvalidOperationException("Armed by a previous lease.");
            factory.SaveFailure.FailWhenSaving = "quotations.quotation-sent.v1";
            await factory.PdfRenderer.RenderAsync(
                (QuotationPdfDocument)RuntimeHelpers.GetUninitializedObject(typeof(QuotationPdfDocument)), Ct);
            factory.ObjectStorage.Upload("left/by/a/test.pdf", [1, 2, 3]);
            factory.PublicObjectStorage.FailingCopyAttempt = 2;
            await factory.PublicObjectStorage.CopyFromPrivateAsync("private/key", "public/key", Ct);
            await factory.PublicObjectStorage.DeleteAsync("public/other", Ct);
            factory.OutboxBaseline = new HashSet<Guid> { Guid.CreateVersion7() };
        }

        await using var next = await RentTheSamePairAsync(used);
        var nextFactory = next.Factory;

        Assert.Equal([RecordingWhatsAppChannelDirectory.Default], nextFactory.WhatsAppChannels.Channels);
        Assert.Empty(nextFactory.WhatsAppChannels.Documents);
        Assert.Empty(nextFactory.WhatsAppSender.Sent);
        Assert.Empty(nextFactory.WhatsAppSender.Messages);
        Assert.Null(nextFactory.WhatsAppSender.LastNumberFormat);
        Assert.Null(nextFactory.WhatsAppSender.Failure);
        Assert.Null(nextFactory.SaveFailure.FailWhenSaving);
        Assert.Null(nextFactory.PdfRenderer.LastDocument);
        Assert.False(nextFactory.ObjectStorage.Exists("left/by/a/test.pdf"));
        Assert.Null(nextFactory.PublicObjectStorage.FailingCopyAttempt);
        Assert.Empty(nextFactory.PublicObjectStorage.Copies);
        Assert.Empty(nextFactory.PublicObjectStorage.DeletedKeys);
        Assert.Null(nextFactory.OutboxBaseline);

        // El contador de intentos de copia también vuelve a cero: armar la falla en el intento 1 tiene que fallar el primero.
        nextFactory.PublicObjectStorage.FailingCopyAttempt = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => nextFactory.PublicObjectStorage.CopyFromPrivateAsync("private/key", "public/key", Ct));
    }

    // Un host del pool vive todo el ensamblado: un cliente que WebApplicationFactory guarda en su lista (_clients) no se suelta
    // hasta que el host se cierra. Casi todas las pruebas crean sus clientes con el ayudante del harness (RegisterTenantAsync y
    // CreateClient), así que es ese el que no puede registrarlos.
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

        var (tenantId, _, registered) = await RegisterTenantAsync(lease.Factory, ManagerPermissions);
        using (registered)
        {
            (await registered.GetAsync(QuotationsUrl(tenantId), Ct)).Dispose();
        }

        Assert.Equal(before, tracked.Count);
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
    private static async Task SeedTenantAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(tenantId);
        var now = DateTimeOffset.UtcNow;
        tenancy.Tenants.Add(Modules.Tenancy.Domain.Tenant.Create(
            id, "quotations-pool-tests", "Quotations Pool Tests", "es-CO", "America/Bogota", "yyyy-MM-dd",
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

    private static async Task<IReadOnlyCollection<string>?> ResolvePermissionsAsync(QepApiFactory factory, Guid subject, Guid tenant)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var authorization = scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IAuthorizationService>();
        return await authorization.ResolvePermissionsAsync(subject, tenant, Ct);
    }

    // La lista privada de WebApplicationFactory con los clientes que crea CreateClient: los dispone al cerrar el host.
    private static System.Collections.IList TrackedClients(QepApiFactory factory)
    {
        var field = typeof(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>).GetField(
            "_clients", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsAssignableFrom<System.Collections.IList>(field.GetValue(factory));
    }
}
