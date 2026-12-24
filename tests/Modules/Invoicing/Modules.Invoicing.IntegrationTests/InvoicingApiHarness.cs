using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Companies.Application;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Invoicing.Application;
using Modules.Siigo.IntegrationTests;
using Modules.Tenancy.Application;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

// Un tope explícito de hilos: cada host propio llena su pool de Npgsql al arrancar (40 conexiones) y el servidor compartido acepta 800.
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Invoicing.IntegrationTests.InvoicingApiHarness.MaxParallelThreads)]

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Lo que comparten las pruebas de Facturación electrónica (spec 2026-12-15), copia de <c>CoordinadoraApiHarness</c> y de
/// <c>SiigoApiHarness</c>: un Postgres compartido por ensamblado, una plantilla migrada, una base por prueba y un host que fija sus claves
/// con <c>UseSetting</c>; nunca las hereda de los user-secrets de quien corre las pruebas. Ninguna prueba llama a Siigo.
/// </summary>
internal static class InvoicingApiHarness
{
    public const int MaxParallelThreads = 8;

    /// <summary>El <c>MaxPoolSize</c> de la cadena de cada host: lo llena al arrancar y lo tiene hasta que se cierra.</summary>
    public const int HostMaxPoolSize = 40;

    private const string TemplateDatabase = "qep_template_invoicing";

    // El servidor arrancado, o la falla que no es pasajera, una vez por ensamblado (SharedServerStart, tests/Shared).
    private static readonly SharedServerStart<PostgreSqlContainer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    private static string TestSecretProtectionKey { get; } =
        Convert.ToBase64String(Enumerable.Range(0, 32).Select(index => (byte)index).ToArray());

    /// <summary>Los permisos de quien siembra empresas y conexiones por las APIs de cada módulo.</summary>
    public static readonly string[] SeedPermissions =
    [
        CompaniesPermissions.CompanyRead,
        CompaniesPermissions.CompanyManage,
        TenancyPermissions.SettingsUpdate,
    ];

    /// <summary>Una base limpia y migrada para esta prueba. Se borra en <c>DisposeAsync</c>.</summary>
    public static async Task<TestDatabase> StartDatabaseAsync()
    {
        var server = await SharedServer.GetAsync();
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

    public static HttpClient CreateClient(WebApplicationFactory<Program> factory, Guid subjectId, Guid tenantId, params string[] permissions)
    {
        var client = factory.CreateClient();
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

    /// <summary>La fila de una factura sembrada en el esquema de hoy: de un pedido (<paramref name="orderId"/>) o de un Cobro de proyecto
    /// (<paramref name="projectChargeId"/>); con los dos o con ninguno, la base la rechaza. En los estados en los que el proveedor ya la
    /// creó lleva su número y el id <c>seed-{origen}</c>.</summary>
    /// <param name="within">La siembra dentro de una transacción de la prueba, que la confirma ella.</param>
    public static async Task InsertInvoiceAsync(
        string connectionString,
        Guid tenantId,
        Guid connectionId,
        string providerKey,
        string status,
        Guid? orderId,
        Guid? projectChargeId,
        NpgsqlTransaction? within = null)
    {
        var sourceId = orderId ?? projectChargeId ?? Guid.CreateVersion7();
        const string Sql =
            """
            INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
                order_id, project_charge_id, kind, status, idempotency_key, request_json, error_code, attempts, order_version, order_changed,
                sending_since, created_by, created_at, updated_at, provider_invoice_id, number)
            VALUES (gen_random_uuid(), @tenant, @provider, @connection, interval '24 hours', interval '8 minutes', interval '10 minutes',
                @order, @charge, @kind, @status, @key, '{}', NULL,
                1, 1, false, CASE WHEN @status = 'Pending' THEN now() - interval '5 minutes' END, gen_random_uuid(),
                now() - interval '10 minutes', now() - interval '5 minutes',
                CASE WHEN @status IN ('Created', 'Stamped', 'StampRejected', 'Annulled') THEN 'seed-' || @source::text END,
                CASE WHEN @status IN ('Created', 'Stamped', 'StampRejected', 'Annulled') THEN 'FV-1-123' END)
            """;
        (string Name, object Value)[] parameters =
        [
            ("tenant", tenantId),
            ("provider", providerKey),
            ("connection", connectionId),
            ("order", (object?)orderId ?? DBNull.Value),
            ("charge", (object?)projectChargeId ?? DBNull.Value),
            ("source", sourceId),
            ("kind", projectChargeId is null ? "Order" : "ProjectCharge"),
            ("status", status),
            ("key", $"seed-{sourceId:N}"[..24]),
        ];
        if (within is null)
        {
            await ExecuteAsync(connectionString, Sql, parameters);
        }
        else
        {
            await using var command = new NpgsqlCommand(Sql, within.Connection, within);
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    public static async Task<T> ScalarAsync<T>(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var value1 = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value1 is null or DBNull ? default! : (T)value1;
    }

    /// <summary><paramref name="OwnerUserId"/> es el titular del tenant, que firma las peticiones de las pruebas.</summary>
    internal sealed record RegisteredTenant(Guid TenantId, Guid OwnerUserId);

    public static async Task<RegisteredTenant> RegisterTenantAsync(WebApplicationFactory<Program> factory)
    {
        using var bootstrap = CreateClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.CreateVersion7():N}@example.com");
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Invoicing Test Org",
                slug = $"org-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var registered = await response.Content.ReadFromJsonAsync<RegisteredDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        return new RegisteredTenant(registered.TenantId, registered.OwnerUserId);
    }

    /// <summary><c>siigo</c> e <c>invoicing</c> no están en <c>DefaultForNewTenants</c>: se prenden por SQL. También los vuelve a
    /// prender después de apagarlos.</summary>
    public static async Task EnableModulesAsync(string connectionString, Guid tenantId)
    {
        foreach (var module in new[] { "siigo", "invoicing" })
        {
            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES (@tenantId, @module, now(), 'manual')
                ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
                """,
                ("tenantId", tenantId),
                ("module", module));
        }
    }

    /// <summary>Una conexión de Siigo creada por los servicios de Integrations (repositorio, cifrado y unidad de trabajo), sin pasar por el
    /// formulario ni el probador: el usuario y la clave son sentinelas que ninguna prueba manda a Siigo.</summary>
    public static async Task<Guid> LinkSiigoConnectionAsync(WebApplicationFactory<Program> factory, Guid tenantId, string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var protector = services.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Siigo,
            tenantId,
            name,
            new Dictionary<string, string>(StringComparer.Ordinal) { [SiigoFieldKeys.Username] = "api@siigo-test.example.co" },
            new Dictionary<string, string>(StringComparer.Ordinal) { [SiigoFieldKeys.AccessKey] = "siigo-access-key-sentinel" },
            protector.Protect,
            Guid.CreateVersion7(),
            services.GetRequiredService<IClock>().UtcNow);
        services.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await services.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    /// <summary>La conexión de <see cref="FakeInvoicingProvider"/>, creada como la de Siigo y enlazada al doble. Usa «API externa», un
    /// proveedor del catálogo que ningún <c>IInvoicingProvider</c> lista (el catálogo no admite una clave de pruebas).</summary>
    public static async Task LinkFakeProviderConnectionAsync(
        WebApplicationFactory<Program> factory, Guid tenantId, FakeInvoicingProvider provider)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var protector = services.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.ExternalApi,
            tenantId,
            "Cuenta de pruebas",
            new Dictionary<string, string>(StringComparer.Ordinal) { [ExternalApiFieldKeys.BaseUrl] = "https://facturas.example.test" },
            new Dictionary<string, string>(StringComparer.Ordinal) { [ExternalApiFieldKeys.ApiKey] = "fake-provider-key-sentinel" },
            protector.Protect,
            Guid.CreateVersion7(),
            services.GetRequiredService<IClock>().UtcNow);
        services.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await services.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        provider.Link(connection.Id);
    }

    /// <summary>Una empresa por la API de Companies, con cuenta de cobro en COP.</summary>
    public static async Task<Guid> CreateCompanyAsync(HttpClient client, Guid tenantId, string name, string taxId)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/companies",
            new
            {
                name,
                bankAccounts = new[] { new { bankName = "Bancolombia", accountNumber = $"{Random.Shared.Next(100000000, 999999999)}", currency = "COP" } },
                taxId,
                country = "CO",
                documentType = "NIT",
                cityId = await AnyCityIdAsync(client),
                phone = "6045551234",
                email = "ventas@ejemplo.example.co",
                address = "Cra 50 # 10-20, Rionegro",
            },
            TestContext.Current.CancellationToken);
        await EnsureSuccessAsync(response);
        var body = await response.Content.ReadFromJsonAsync<IdDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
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

    /// <summary>Como <c>EnsureSuccessStatusCode</c>, pero el mensaje lleva el cuerpo del problema.</summary>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri?.AbsolutePath}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        }
    }

    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        var server = await DockerTransientRetry.RunAsync(StartServerContainerAsync);
        try
        {
            await CreateTemplateAsync(server);
        }
        catch
        {
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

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
                $"invoicing-harness: the shared Postgres did not start ({exception.GetType().Name}: {exception.Message})");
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
                $"invoicing-harness: could not dispose a failed Postgres container ({exception.GetType().Name})");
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
        public string GetConnectionString() => ConnectionStringFor(server, name);

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(GetConnectionString()));
            await ExecuteAdminAsync(server, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    /// <summary>La cadena con la que el host se conecta: la de la base con <c>MaxPoolSize</c> en 40.</summary>
    public static string HostConnectionString(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = HostMaxPoolSize }.ConnectionString;

    /// <param name="configureServices">Lo que una prueba añade o reemplaza en el host: un proveedor de pruebas, el reloj.</param>
    public sealed class QepApiFactory(string connectionString, Action<IServiceCollection>? configureServices = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            if (configureServices is not null)
            {
                builder.ConfigureTestServices(configureServices);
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
            // Los workers de Messaging no corren solos durante una prueba de Facturación.
            builder.UseSetting("Messaging:Workers:DeliveryPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:MediaPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:CampaignPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:ScheduledPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:PurgeIntervalHours", "24");
            // La conexión guarda la clave de acceso cifrada: sin llave, LinkSiigoConnectionAsync no puede crearla.
            builder.UseSetting("Integrations:SecretProtection:ActiveKeyId", "test");
            builder.UseSetting("Integrations:SecretProtection:Keys:test", TestSecretProtectionKey);
            builder.UseSetting("Integrations:SecretProtection:Keys:k1", string.Empty);
            builder.UseSetting("Siigo:PartnerId", "qepTest");
            // El worker de las tandas no corre solo durante una prueba: cada prueba lo corre a mano con DrainAsync.
            builder.UseSetting("Invoicing:Batches:PollSeconds", "3600");
        }
    }

    private sealed record RegisteredDto(Guid TenantId, Guid OwnerUserId);

    private sealed record IdDto(Guid Id);
}

/// <summary>
/// El mundo de una prueba de Facturación electrónica: un tenant con <c>siigo</c> e <c>invoicing</c> prendidos, dos conexiones de Siigo
/// («Siigo principal» y «Siigo norte») y dos empresas («Café La Montaña SAS», NIT 900123456, y «Distribuidora Norte SAS», NIT 901222333),
/// con un cliente que sólo tiene <c>invoicing.settings.manage</c>. Datos de seed con nombres inventados.
/// </summary>
internal sealed class InvoicingWorld : IAsyncDisposable
{
    private readonly InvoicingApiHarness.TestDatabase _database;

    private InvoicingWorld(
        InvoicingApiHarness.TestDatabase database,
        InvoicingApiHarness.QepApiFactory factory,
        HttpClient client,
        InvoicingApiHarness.RegisteredTenant tenant,
        Guid mainConnection,
        Guid northConnection,
        Guid cafeCompany,
        Guid northCompany)
    {
        _database = database;
        Factory = factory;
        Client = client;
        TenantId = tenant.TenantId;
        OwnerUserId = tenant.OwnerUserId;
        MainConnection = mainConnection;
        NorthConnection = northConnection;
        CafeCompany = cafeCompany;
        NorthCompany = northCompany;
    }

    public InvoicingApiHarness.QepApiFactory Factory { get; }

    /// <summary>El cliente con <c>invoicing.settings.manage</c>.</summary>
    public HttpClient Client { get; }

    public Guid TenantId { get; }

    public Guid OwnerUserId { get; }

    /// <summary>«Siigo principal».</summary>
    public Guid MainConnection { get; }

    /// <summary>«Siigo norte».</summary>
    public Guid NorthConnection { get; }

    /// <summary>«Café La Montaña SAS».</summary>
    public Guid CafeCompany { get; }

    /// <summary>«Distribuidora Norte SAS».</summary>
    public Guid NorthCompany { get; }

    public string ConnectionString => _database.GetConnectionString();

    public string CompaniesRoute => $"/api/v1/tenants/{TenantId}/invoicing/companies";

    public string ProviderRoute(Guid companyId) => $"{CompaniesRoute}/{companyId}/provider";

    /// <param name="withConnections">Sin las dos conexiones de Siigo (los ids de conexión quedan en <see cref="Guid.Empty"/>): la mesa
    /// «sin conexiones» de la pantalla.</param>
    public static async Task<InvoicingWorld> CreateAsync(
        bool withConnections = true, Action<IServiceCollection>? configureServices = null)
    {
        var database = await InvoicingApiHarness.StartDatabaseAsync();
        var factory = new InvoicingApiHarness.QepApiFactory(database.GetConnectionString(), configureServices);
        try
        {
            var tenant = await InvoicingApiHarness.RegisterTenantAsync(factory);
            await InvoicingApiHarness.EnableModulesAsync(database.GetConnectionString(), tenant.TenantId);
            var main = withConnections
                ? await InvoicingApiHarness.LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo principal")
                : Guid.Empty;
            var north = withConnections
                ? await InvoicingApiHarness.LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo norte")
                : Guid.Empty;
            // El proveedor de pruebas, si el host lo registró, también necesita su conexión de Integraciones.
            await using (var providers = factory.Services.CreateAsyncScope())
            {
                foreach (var fake in providers.ServiceProvider.GetServices<IInvoicingProvider>().OfType<FakeInvoicingProvider>())
                {
                    await InvoicingApiHarness.LinkFakeProviderConnectionAsync(factory, tenant.TenantId, fake);
                }
            }

            using var seed = InvoicingApiHarness.CreateClient(
                factory, tenant.OwnerUserId, tenant.TenantId, InvoicingApiHarness.SeedPermissions);
            var cafe = await InvoicingApiHarness.CreateCompanyAsync(seed, tenant.TenantId, "Café La Montaña SAS", "900123456");
            var distributor = await InvoicingApiHarness.CreateCompanyAsync(seed, tenant.TenantId, "Distribuidora Norte SAS", "901222333");
            var client = InvoicingApiHarness.CreateClient(
                factory, tenant.OwnerUserId, tenant.TenantId, InvoicingPermissions.SettingsManage);
            return new InvoicingWorld(database, factory, client, tenant, main, north, cafe, distributor);
        }
        catch
        {
            await factory.DisposeAsync();
            await database.DisposeAsync();
            throw;
        }
    }

    /// <summary>Un cliente más del mismo tenant con los permisos que se pidan.</summary>
    public HttpClient ClientWith(params string[] permissions) =>
        InvoicingApiHarness.CreateClient(Factory, OwnerUserId, TenantId, permissions);

    /// <summary>El <c>PUT …/provider</c> con <c>If-Match</c>; <paramref name="connectionId"/> nulo es «Sin proveedor».</summary>
    public async Task<(HttpRequestMessage Request, HttpResponseMessage Response)> PutProviderAsync(
        Guid companyId, Guid? connectionId, string? ifMatch, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, ProviderRoute(companyId))
        {
            Content = JsonContent.Create(new { connectionId }),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        var response = await (client ?? Client).SendAsync(request, TestContext.Current.CancellationToken);
        return (request, response);
    }

    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    /// <summary>Asigna la conexión a la empresa por la ruta nueva y exige 200 (la siembra de las pruebas).</summary>
    public async Task AssignAsync(Guid companyId, Guid connectionId, long expectedVersion)
    {
        var (_, response) = await PutProviderAsync(companyId, connectionId, $"\"{expectedVersion}\"");
        await InvoicingApiHarness.EnsureSuccessAsync(response);
    }

    /// <summary>Pausa la conexión por su ruta de Integraciones, con el <c>If-Match</c> de la versión que tiene, y exige 200.</summary>
    public async Task PauseConnectionAsync(Guid connectionId)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = ClientWith(IntegrationsPermissions.ConnectionRead, IntegrationsPermissions.ConnectionManage);
        var route = $"/api/v1/tenants/{TenantId}/integrations/connections/{connectionId}";
        var connection = await client.GetFromJsonAsync<JsonElement>(route, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{route}/pause");
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{connection.GetProperty("version").GetInt64()}\"");
        using var response = await client.SendAsync(request, ct);
        await InvoicingApiHarness.EnsureSuccessAsync(response);
    }

    public string ConnectionRoute(Guid connectionId) => $"/api/v1/tenants/{TenantId}/integrations/connections/{connectionId}";

    /// <summary>El <c>DELETE</c> de la conexión por su ruta de Integraciones, con el <c>If-Match</c> de la versión que tiene ahora.</summary>
    public async Task<(HttpStatusCode Status, JsonElement Body)> DeleteConnectionAsync(Guid connectionId, string? evidence = null)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = ClientWith(IntegrationsPermissions.ConnectionRead, IntegrationsPermissions.ConnectionManage);
        var connection = await client.GetFromJsonAsync<JsonElement>(ConnectionRoute(connectionId), ct);
        using var request = new HttpRequestMessage(HttpMethod.Delete, ConnectionRoute(connectionId));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{connection.GetProperty("version").GetInt64()}\"");
        using var response = await client.SendAsync(request, ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, null, response);
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    public Task<Guid?> SettingsCompanyAsync(Guid connectionId) =>
        InvoicingApiHarness.ScalarAsync<Guid?>(
            ConnectionString, "SELECT company_id FROM siigo.settings WHERE connection_id = @connection", ("connection", connectionId));

    /// <summary>Una factura sembrada a mano, en el estado que se pida, de un pedido inventado y sin llamar al proveedor. En los estados en
    /// los que el proveedor ya la creó lleva su número y su id.</summary>
    /// <param name="tenantId">Otro tenant que el del mundo.</param>
    /// <param name="within">La siembra dentro de una transacción de la prueba, que la confirma ella.</param>
    public async Task<Guid> SeedInvoiceAsync(
        Guid connectionId, string status, Guid? tenantId = null, NpgsqlTransaction? within = null)
    {
        var orderId = Guid.CreateVersion7();
        await InvoicingApiHarness.InsertInvoiceAsync(
            ConnectionString, tenantId ?? TenantId, connectionId, "siigo", status, orderId, projectChargeId: null, within);
        return orderId;
    }

    /// <summary>Como <see cref="SeedInvoiceAsync"/>, pero de un Cobro de proyecto: sin pedido. El cobro es el de
    /// <paramref name="projectChargeId"/> o, si no se da, uno inventado. Devuelve su id.</summary>
    public async Task<Guid> SeedProjectChargeInvoiceAsync(
        Guid connectionId, string status, string providerKey = "siigo", Guid? projectChargeId = null)
    {
        var chargeId = projectChargeId ?? Guid.CreateVersion7();
        await InvoicingApiHarness.InsertInvoiceAsync(
            ConnectionString, TenantId, connectionId, providerKey, status, orderId: null, chargeId);
        return chargeId;
    }

    /// <summary>Una falla sembrada a mano, sin llamar al proveedor, con datos inventados.</summary>
    /// <param name="tenantId">Otro tenant que el del mundo.</param>
    public async Task<Guid> SeedCallFailureAsync(
        string providerKey = "siigo",
        string operation = "InvoiceCreate",
        int status = 400,
        int minutesAgo = 5,
        Guid? tenantId = null,
        string? idempotencyKey = "abc123",
        string providerInvoiceId = "sid-1",
        string requestCurl = "curl.exe -X POST \"https://api.example.co/v1/invoices\"",
        string responseBody = """{"Errors":[{"Code":"invalid_customer"}]}""")
    {
        var id = Guid.CreateVersion7();
        await InvoicingApiHarness.ExecuteAsync(
            ConnectionString,
            """
            INSERT INTO invoicing.call_failures
                (id, tenant_id, provider_key, connection_id, operation, method, path, status, reason, idempotency_key, provider_invoice_id,
                 request_curl, response_body, trace_id, occurred_at)
            VALUES (@id, @tenant, @provider, gen_random_uuid(), @operation, 'POST', 'v1/invoices', @status, @reason, @key, @invoice,
                @curl, @body, 'trace-1', now() - make_interval(mins => @minutes))
            """,
            ("id", id),
            ("tenant", tenantId ?? TenantId),
            ("provider", providerKey),
            ("operation", operation),
            ("status", status),
            ("reason", $"http_{status}"),
            ("key", (object?)idempotencyKey ?? DBNull.Value),
            ("invoice", providerInvoiceId),
            ("curl", requestCurl),
            ("body", responseBody),
            ("minutes", minutesAgo));
        return id;
    }

    /// <summary>El id con el que el Siigo simulado crea la factura de <see cref="AnswerSiigoIssuedInvoice"/>.</summary>
    public const string SiigoInvoiceId = "d1b6c0a2-77aa-4e5f-9a0c-0a1b2c3d4e5f";

    /// <summary>El cliente real de Siigo queda; la red es <paramref name="siigo"/>.</summary>
    public static void UseSimulatedSiigo(IServiceCollection services, FakeSiigoApi siigo) =>
        // El mismo nombre que SiigoApiClient.HttpClientName, que es interno.
        services.AddHttpClient("siigo").ConfigurePrimaryHttpMessageHandler(siigo.CreateHandler);

    /// <summary>El café facturando con «Siigo principal» ya configurada contra el Siigo simulado, y un pedido pagado.</summary>
    public async Task<PaidOrder> PrepareSiigoIssueAsync(FakeSiigoApi siigo)
    {
        await AssignAsync(CafeCompany, MainConnection, expectedVersion: 0);
        var order = await this.SeedPaidOrderAsync();
        siigo.AddProduct("p-100", InvoicingOrderSeed.ProductCode, "Aceite esencial Siigo");
        await this.ConfigureSiigoAsync(MainConnection, order);
        siigo.OnRequest("/v1/customers", AnswerSiigoCustomers);
        return order;
    }

    /// <summary>El cliente no existe en Siigo y se crea.</summary>
    public static HttpResponseMessage AnswerSiigoCustomers(FakeSiigoCall call) => call.Method == HttpMethod.Get
        ? FakeSiigoApi.Respond(HttpStatusCode.OK, """{"pagination":{"page":1,"page_size":25,"total_results":0},"results":[]}""")
        : FakeSiigoApi.Respond(HttpStatusCode.Created, """{"id":"c-1","identification":"900555444","active":true}""");

    /// <summary>Siigo contesta la factura <c>FV-1-123</c>, su PDF y la consulta como anulada.</summary>
    public static void AnswerSiigoIssuedInvoice(FakeSiigoApi siigo)
    {
        siigo.On("/v1/invoices", HttpStatusCode.Created, $$$"""{"id":"{{{SiigoInvoiceId}}}","name":"FV-1-123","total":35700}""");
        siigo.On($"/v1/invoices/{SiigoInvoiceId}/pdf", HttpStatusCode.OK, """{"base64":"JVBERi0xLjQ="}""");
        siigo.On(
            $"/v1/invoices/{SiigoInvoiceId}", HttpStatusCode.OK,
            $$$"""{"id":"{{{SiigoInvoiceId}}}","annulled":true,"stamp":{"status":"Draft"}}""");
    }

    /// <summary>Los candados advisory sin conceder de la base de ESTA prueba (<c>pg_locks</c> es de todo el servidor). Con
    /// <paramref name="key"/>, sólo los de esa clave.</summary>
    public Task<long> UngrantedAdvisoryLocksAsync(string? key = null)
    {
        const string Sql =
            """
            SELECT count(*) FROM pg_locks l
            WHERE l.locktype = 'advisory' AND NOT l.granted
              AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """;
        return key is null
            ? InvoicingApiHarness.ScalarAsync<long>(ConnectionString, Sql)
            : InvoicingApiHarness.ScalarAsync<long>(
                ConnectionString,
                Sql + " AND ((l.classid::bigint << 32) | l.objid::bigint) = hashtextextended(@key, 0)",
                ("key", key));
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        await _database.DisposeAsync();
    }
}
