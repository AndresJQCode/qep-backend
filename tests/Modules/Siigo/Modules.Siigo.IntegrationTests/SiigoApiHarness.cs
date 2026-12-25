using System.Net.Http.Headers;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Invoicing.Infrastructure.Batches;
using Modules.Tenancy.Application;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

// Un tope explícito de hilos: cada host propio llena su pool de Npgsql al arrancar y el servidor compartido tiene que aguantar
// el peor caso (SiigoTestPoolTests.TheSharedServerFitsTheWorstCaseOfTheAssembly).
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Siigo.IntegrationTests.SiigoApiHarness.MaxParallelThreads)]

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Lo que comparten las pruebas de Siigo (spec 2026-11-18), copia de <c>ShopifyApiHarness</c>: contenedor compartido, plantilla
/// migrada, una base por prueba y un host que fija sus claves con <c>UseSetting</c>; nunca las hereda de los user-secrets de quien
/// corre las pruebas. Ninguna prueba llama a Siigo: el doble de su API llega con la primera que lo necesita.
/// </summary>
internal static class SiigoApiHarness
{
    /// <summary>Las pruebas que corren a la vez (<c>CollectionBehavior</c>, arriba) y el cupo del pool. Sin tope eran una por
    /// procesador (32 en la máquina del owner), y con hosts propios de 42 conexiones el servidor respondía 53300 (Shopify,
    /// 2026-11-30).</summary>
    public const int MaxParallelThreads = 16;

    /// <summary>El <c>MaxPoolSize</c> de la cadena de cada host. Un host propio lo llena al arrancar (los inicializadores de cada
    /// módulo corren a la vez: 45 a 47 conexiones medidas sin un tope menor) y lo tiene hasta que se cierra.</summary>
    public const int HostMaxPoolSize = 40;

    /// <summary>Las conexiones de un host propio en el peor caso: su pool lleno y dos más (medido: 42 con 40).</summary>
    public const int OwnHostConnections = HostMaxPoolSize + 2;

    /// <summary>El <c>Partner-Id</c> de las pruebas.</summary>
    public const string PartnerId = "qepTest";

    private const string TemplateDatabase = "qep_template_siigo";

    // El servidor arrancado, o la falla que no es pasajera, una vez por ensamblado (SharedServerStart, tests/Shared): un
    // transitorio de Docker se reintenta y una plantilla rota hace fallar al instante a todas las pruebas, no de a una.
    private static readonly SharedServerStart<PostgreSqlContainer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    private static string TestSecretProtectionKey { get; } =
        Convert.ToBase64String(Enumerable.Range(0, 32).Select(index => (byte)index).ToArray());

    /// <summary>Un par base + host prestado del pool (<see cref="SiigoTestPool"/>): la forma normal de una prueba que corre con la
    /// configuración por defecto. Sus ayudantes siguen recibiendo <c>lease.Database</c> y piden el host con <see cref="FactoryFor"/>,
    /// que les da el del par. El host no corre <c>IHostedService</c> (el worker de las tandas se corre a mano con
    /// <see cref="BatchWorkerOf"/>); una prueba que espera un worker que corre solo, que deriva el host (<c>WithWebHostBuilder</c>) o
    /// que deja DDL sigue con <see cref="StartDatabaseAsync"/>.</summary>
    public static Task<PooledLease> RentAsync() => SiigoTestPool.RentAsync();

    /// <summary>El host de las pruebas sobre <paramref name="connectionString"/>, con su doble de Siigo: el del par si la base es de un
    /// préstamo del pool (con el cliente de Siigo apuntando a <paramref name="siigo"/>; sin doble, uno nuevo), uno nuevo si no (y ese
    /// lo dispone la prueba). Un préstamo da un solo host: pedir un segundo sobre la misma base lanza.</summary>
    public static QepApiFactory FactoryFor(string connectionString, FakeSiigoApi? siigo = null) =>
        SiigoTestPool.HandOutFactory(connectionString, siigo ?? new FakeSiigoApi()) ?? new QepApiFactory(connectionString, siigo);

    /// <summary>El worker de las tandas para correrlo a mano (<c>DrainAsync</c>): el registrado en un host propio; en uno del pool, que
    /// no registra workers, uno creado con los servicios del host (no guarda estado entre pasadas).</summary>
    internal static InvoiceBatchWorker BatchWorkerOf(WebApplicationFactory<Program> factory) =>
        factory.Services.GetServices<IHostedService>().OfType<InvoiceBatchWorker>().SingleOrDefault()
            ?? ActivatorUtilities.CreateInstance<InvoiceBatchWorker>(factory.Services);

    /// <summary>Una base limpia y migrada para esta prueba. Se borra en <c>DisposeAsync</c>.</summary>
    public static async Task<TestDatabase> StartDatabaseAsync()
    {
        var server = await SharedServerAsync();
        var name = $"t_{Guid.CreateVersion7():N}";
        await CloneGate.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            await ExecuteAdminAsync(server, $"CREATE DATABASE \"{name}\" TEMPLATE \"{TemplateDatabase}\"");
        }
        finally
        {
            CloneGate.Release();
        }

        return new TestDatabase(server, name);
    }

    // Sin que la fábrica lo guarde (CreateUntrackedClient): un host del pool vive todo el ensamblado y su lista de clientes sólo
    // crecería. Mismas opciones que factory.CreateClient(); el cliente lo dispone la prueba.
    public static HttpClient CreateClient(WebApplicationFactory<Program> factory, Guid subjectId, Guid tenantId, params string[] permissions)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    public static async Task ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary><paramref name="Email"/> es el del owner, que es el asesor de los pedidos que crea (y el vendedor en Siigo).</summary>
    internal sealed record RegisteredTenant(Guid TenantId, Guid OwnerUserId, string Email);

    /// <summary>Copia de <c>ShopifyApiHarness.RegisterTenantAsync</c>, en Bogotá.</summary>
    public static async Task<RegisteredTenant> RegisterTenantAsync(WebApplicationFactory<Program> factory)
    {
        var email = $"owner-{Guid.CreateVersion7():N}@example.com";
        using var bootstrap = CreateClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", email);
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Siigo Test Org",
                slug = $"org-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var registered = await response.Content.ReadFromJsonAsync<RegisteredDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        return new RegisteredTenant(registered.TenantId, registered.OwnerUserId, email);
    }

    /// <summary>Prende <c>invoicing</c> y <c>siigo</c>, que no están en <c>DefaultForNewTenants</c>: se prenden por SQL, como <c>pos</c>.
    /// También los vuelve a prender después de apagarlos. <c>siigo</c> sigue aquí porque a la conexión de Siigo todavía la consume sólo
    /// ese módulo.</summary>
    public static Task EnableSiigoAsync(string connectionString, Guid tenantId) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES (@tenantId, 'siigo', now(), 'manual'), (@tenantId, 'invoicing', now(), 'manual')
            ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
            """,
            ("tenantId", tenantId));

    /// <summary>Que la empresa facture con esa conexión, por la ruta de Facturación electrónica. <paramref name="version"/> es la de la
    /// asignación de la empresa: 0 mientras no tenga fila.</summary>
    public static async Task<HttpResponseMessage> AssignConnectionAsync(
        HttpClient client, Guid tenantId, Guid companyId, Guid connectionId, long version = 0)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{tenantId}/invoicing/companies/{companyId}/provider")
        {
            Content = JsonContent.Create(new { connectionId }),
        };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Una conexión de Siigo creada por los servicios de Integrations (repositorio, cifrado y unidad de trabajo), sin pasar por el
    /// formulario ni el probador: el usuario y la clave son sentinelas que ninguna prueba manda a Siigo.
    /// </summary>
    public static async Task<Guid> LinkSiigoConnectionAsync(WebApplicationFactory<Program> factory, Guid tenantId, string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var protector = services.GetRequiredService<ISecretProtector>();
        var now = services.GetRequiredService<IClock>().UtcNow;
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Siigo,
            tenantId,
            name,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SiigoFieldKeys.Username] = "api@siigo-test.example.co",
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SiigoFieldKeys.AccessKey] = "siigo-access-key-sentinel",
            },
            protector.Protect,
            Guid.CreateVersion7(),
            now);
        services.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await services.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    /// <summary>Lo que hace falta para sembrar empresas, tasas y productos por las APIs de cada módulo.</summary>
    public static readonly string[] SeedPermissions =
    [
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
        CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage,
        CompaniesPermissions.CompanyRead,
        CompaniesPermissions.CompanyManage,
        TenancyPermissions.SettingsUpdate,
    ];

    public static async Task<T> ScalarAsync<T>(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    internal sealed record CompanyRef(Guid Id, string BankName, string AccountNumber);

    /// <summary>La empresa con su cuenta de cobro en <paramref name="currency"/> (la que el pedido congela en <c>BillingAccount</c>) y, si
    /// se pide, tasas de retención asignadas.</summary>
    public static async Task<CompanyRef> CreateCompanyAsync(
        HttpClient client,
        Guid tenantId,
        string name = "Origen Botánico SAS",
        IReadOnlyList<Guid>? withholdingTaxRateIds = null,
        string currency = "COP")
    {
        var accountNumber = $"{Random.Shared.Next(100000000, 999999999)}";
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/companies",
            new
            {
                name,
                bankAccounts = new[] { new { bankName = "Bancolombia", accountNumber, currency } },
                taxId = $"901.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-2",
                country = "CO",
                documentType = "NIT",
                cityId = await AnyCityIdAsync(client),
                phone = "6045551234",
                email = "ventas@origen.example.co",
                address = "Cra 50 # 10-20, Rionegro",
                withholdingTaxRateIds,
            },
            TestContext.Current.CancellationToken);
        await EnsureSuccessAsync(response);
        return new CompanyRef(await ReadIdAsync(response), "Bancolombia", accountNumber);
    }

    /// <summary>Una tasa de IVA (el tipo por defecto) o, con <paramref name="type"/>, de otro tipo (<c>Retefuente</c>).</summary>
    public static async Task<Guid> CreateTaxRateAsync(
        HttpClient client, Guid tenantId, string name, decimal percentage, string? type = null, string? country = null, Guid? cityId = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates",
            new { name, percentage, type, country, cityId },
            TestContext.Current.CancellationToken);
        await EnsureSuccessAsync(response);
        return await ReadIdAsync(response);
    }

    /// <summary>Un producto con una sola variante (el código va en la variante), precio COP de lista y, si se pide, precio en USD.</summary>
    public static async Task<Guid> CreateProductAsync(
        HttpClient client, Guid tenantId, string code, string name, decimal priceCop, Guid? taxRateId, decimal? priceUsd = null)
    {
        var prices = new Dictionary<string, decimal> { ["COP"] = priceCop };
        if (priceUsd is { } usd)
        {
            prices["USD"] = usd;
        }

        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name,
                taxRateId,
                variants = new[]
                {
                    new
                    {
                        code,
                        pricing = new
                        {
                            prices,
                            scales = new object[]
                            {
                                new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 },
                            },
                            packagingUnits = Array.Empty<int>(),
                        },
                    },
                },
            },
            TestContext.Current.CancellationToken);
        await EnsureSuccessAsync(response);
        return await ReadIdAsync(response);
    }

    public static async Task<Guid> AnyCityIdAsync(HttpClient client)
    {
        var departments = await client.GetFromJsonAsync<List<IdDto>>("/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);
        foreach (var department in departments)
        {
            var cities = await client.GetFromJsonAsync<List<IdDto>>(
                $"/api/v1/cities?departmentId={department.Id}", TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                return cities[0].Id;
            }
        }

        throw new InvalidOperationException("No seeded DIVIPOLA department has at least one city.");
    }

    /// <summary>Como <c>EnsureSuccessStatusCode</c>, pero el mensaje lleva el cuerpo del problema: sin él, un 422 de una siembra no dice
    /// qué campo rechazó.</summary>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{(int)response.StatusCode} {response.RequestMessage?.RequestUri?.AbsolutePath}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        }
    }

    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<IdDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    private static Task<PostgreSqlContainer> SharedServerAsync() => SharedServer.GetAsync();

    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        var server = await DockerTransientRetry.RunAsync(StartServerContainerAsync);
        try
        {
            await CreateTemplateAsync(server);
        }
        catch
        {
            // La plantilla falló con el contenedor ya arriba: sin esto quedaría vivo y el siguiente intento levantaría otro.
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

    // Un intento: un contenedor que no llega a estar listo se dispone antes de lanzar, para que el reintento no deje otro vivo.
    private static async Task<PostgreSqlContainer> StartServerContainerAsync()
    {
        // Sin el token de una prueba: el servidor es de todas, y cancelar la primera no puede dejar a las demás sin base.
        var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .WithCommand("-c", "max_connections=800")
            .Build();
        try
        {
            await server.StartWithCleanPoolAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            TestContext.Current.SendDiagnosticMessage(
                $"siigo-harness: the shared Postgres did not start ({exception.GetType().Name}: {exception.Message})");
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

    private static async Task DisposeQuietlyAsync(PostgreSqlContainer server)
    {
        try
        {
            await server.DisposeAsync();
        }
#pragma warning disable CA1031 // El contenedor ya falló: la excepción que importa es la del arranque, no la de su cierre.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TestContext.Current.SendDiagnosticMessage(
                $"siigo-harness: could not dispose a failed Postgres container ({exception.GetType().Name})");
        }
    }

    private static async Task CreateTemplateAsync(PostgreSqlContainer server)
    {
        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{TemplateDatabase}\"");

        // El host migra al arrancar: arrancarlo una vez contra la plantilla la deja con todo.
        using (var factory = new QepApiFactory(ConnectionStringFor(server, TemplateDatabase)))
        using (factory.CreateClient())
        {
        }

        // Una conexión viva a la plantilla haría fallar todos los clones.
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync(server, $"ALTER DATABASE \"{TemplateDatabase}\" WITH ALLOW_CONNECTIONS false");
    }

    private static string ConnectionStringFor(PostgreSqlContainer server, string database) =>
        new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = database }.ConnectionString;

    private static async Task ExecuteAdminAsync(PostgreSqlContainer server, string sql)
    {
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>La base de una prueba.</summary>
    public sealed class TestDatabase(PostgreSqlContainer server, string name) : IAsyncDisposable
    {
        /// <summary>La base es de un par del pool (<see cref="SiigoTestPool"/>): la borra el pool al descartar el par, y
        /// <see cref="DisposeAsync"/> no hace nada. Así las pruebas que pasaron al pool siguen recibiendo un <c>TestDatabase</c>
        /// (<c>var database = lease.Database;</c>) y sus ayudantes no cambian.</summary>
        internal bool OwnedByPool { get; set; }

        public string GetConnectionString() => ConnectionStringFor(server, name);

        public async ValueTask DisposeAsync()
        {
            if (OwnedByPool)
            {
                return;
            }

            NpgsqlConnection.ClearPool(new NpgsqlConnection(GetConnectionString()));
            await ExecuteAdminAsync(server, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    /// <summary>La cadena con la que el host se conecta: la de la base con <c>MaxPoolSize</c> en 40 (cada host tiene su pool de
    /// Npgsql y el servidor acepta 800 conexiones). El pool del ensamblado usa ésta como cadena del par, para que su
    /// <c>NpgsqlConnection.ClearPool</c> suelte las conexiones del host.</summary>
    public static string HostConnectionString(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = HostMaxPoolSize }.ConnectionString;

    /// <param name="siigo">Si viene, es el handler primario del cliente nombrado <c>siigo</c>: ninguna prueba llama a Siigo.</param>
    /// <param name="pooled">
    /// El host de un par del pool (<see cref="SiigoTestPool"/>): sin <c>IHostedService</c>, con el cliente de Siigo apuntando al doble
    /// de la prueba en curso (<see cref="Siigo"/>, lo cambia <see cref="FactoryFor"/>), y dueño del pool: el <c>Dispose()</c> de una
    /// prueba (<c>InvoicingWorld.Dispose</c>, <c>using var factory</c>) no lo cierra; sólo el <c>DisposeAsync</c> del pool.
    /// </param>
    public sealed class QepApiFactory(string connectionString, FakeSiigoApi? siigo = null, bool pooled = false) : WebApplicationFactory<Program>
    {
        private int _handedOut;
        private bool _disposingAsync;

        /// <summary>El doble de Siigo con el que habla el cliente nombrado <c>siigo</c>. En un host del pool es el de la prueba en curso
        /// (lo cambia <see cref="FactoryFor"/> y vuelve a uno nuevo al devolver el par); en uno propio, el del constructor.</summary>
        public FakeSiigoApi Siigo { get; set; } = siigo ?? new FakeSiigoApi();

        /// <summary>Lo entrega <see cref="FactoryFor"/> una vez por préstamo: <c>false</c> si ya lo entregó.</summary>
        internal bool TryHandOut() => Interlocked.Exchange(ref _handedOut, 1) == 0;

        /// <summary>Deja el doble de Siigo y la entrega como recién creados, para el préstamo siguiente del mismo par: sin esto, la
        /// prueba siguiente hablaría con el doble que armó la anterior.</summary>
        internal void ResetTestDoubles()
        {
            Siigo = new FakeSiigoApi();
            Volatile.Write(ref _handedOut, 0);
        }

        public override async ValueTask DisposeAsync()
        {
            _disposingAsync = true;
            await base.DisposeAsync();
        }

        // El Dispose() de una prueba sobre el host del pool no lo cierra (ver «pooled»): el par vuelve al pool y lo usa la siguiente.
        // WebApplicationFactory.DisposeAsync termina llamando a Dispose(true), y ese sí pasa.
        protected override void Dispose(bool disposing)
        {
            if (pooled && !_disposingAsync)
            {
                return;
            }

            base.Dispose(disposing);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            if (pooled)
            {
                builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
            }

            if (siigo is not null || pooled)
            {
                // El mismo nombre que SiigoApiClient.HttpClientName, que es interno: el cliente real queda, la red es de mentira. El
                // handler pregunta en cada petición por el doble vigente: en el pool cambia de prueba en prueba, y la cadena de
                // handlers de IHttpClientFactory vive minutos.
                builder.ConfigureTestServices(services => services
                    .AddHttpClient("siigo")
                    .ConfigurePrimaryHttpMessageHandler(() => new CurrentSiigoHandler(this)));
                // El probador de credenciales de Integrations (editar una conexión) usa su propio cliente: otro doble, que siempre
                // acepta, para que la prueba de credenciales pase y lo que se ejerza sea el cliente real de Siigo.
                builder.ConfigureTestServices(services => services
                    .AddHttpClient("integrations.siigo")
                    .ConfigurePrimaryHttpMessageHandler(() => new FakeSiigoApi().CreateHandler()));
            }

            builder.UseSetting("ConnectionStrings:QepDatabase", HostConnectionString(connectionString));
            // Fijados, nunca heredados: los user-secrets de quien corre las pruebas pueden prender la semilla o apuntar a otro lado.
            builder.UseSetting("Platform:OperatorTenantId", string.Empty);
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting("Seed:ExportLoad:Quotations", "0");
            builder.UseSetting("Entitlements:GrantDefaultModulesOnSignup", "true");
            // Los workers de Messaging no corren solos durante una prueba de Siigo.
            builder.UseSetting("Messaging:Workers:DeliveryPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:MediaPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:CampaignPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:ScheduledPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:PurgeIntervalHours", "24");
            // La conexión guarda la clave de acceso cifrada: sin llave, LinkSiigoConnectionAsync no puede crearla. Calculada, no
            // escrita, como en IntegrationsApiHarness.
            builder.UseSetting("Integrations:SecretProtection:ActiveKeyId", "test");
            builder.UseSetting("Integrations:SecretProtection:Keys:test", TestSecretProtectionKey);
            builder.UseSetting("Integrations:SecretProtection:Keys:k1", string.Empty);
            builder.UseSetting("Siigo:PartnerId", PartnerId);
            // El worker de las tandas no corre solo durante una prueba: cada prueba lo corre a mano con DrainAsync.
            builder.UseSetting("Invoicing:Batches:PollSeconds", "3600");
        }

        // Cada petición va al doble vigente de la fábrica (Siigo), no al que había cuando IHttpClientFactory armó la cadena.
        private sealed class CurrentSiigoHandler(QepApiFactory factory) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                using var invoker = new HttpMessageInvoker(factory.Siigo.CreateHandler());
                return await invoker.SendAsync(request, cancellationToken);
            }
        }
    }

    private sealed record RegisteredDto(Guid TenantId, Guid OwnerUserId);

    private sealed record IdDto(Guid Id);
}
