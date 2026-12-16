using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Modules.Coordinadora.Application;
using Modules.Customers.Application;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

// Un tope explícito de hilos: cada prueba levanta su host (llena su pool de Npgsql al arrancar) y el servidor compartido tiene que
// aguantar el peor caso: 4 × 42 conexiones contra max_connections = 800.
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Coordinadora.IntegrationTests.CoordinadoraApiHarness.MaxParallelThreads)]

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>
/// Lo que comparten las pruebas de Coordinadora (spec 2026-11-21 §11), calcado de <c>SiigoApiHarness</c>: contenedor compartido, plantilla
/// migrada por el arranque del host, una base por prueba y un host que fija sus claves con <c>UseSetting</c>; nunca las hereda de los
/// user-secrets de quien corre las pruebas. <b>Sin el pool de pares</b>: cada prueba tiene host propio porque el doble de Coordinadora anota
/// llamadas y algunas pruebas cruzan dos peticiones. Ninguna prueba llama a Coordinadora: el cliente nombrado <c>coordinadora</c> habla con
/// <see cref="FakeCoordinadoraApi"/>. Que el host arranque prueba además que <c>ValidateOnStart</c> de <c>Coordinadora</c> acepta la sección.
/// </summary>
internal static class CoordinadoraApiHarness
{
    public const int MaxParallelThreads = 4;

    /// <summary>El <c>MaxPoolSize</c> de la cadena de cada host (mismo valor que Siigo).</summary>
    public const int HostMaxPoolSize = 40;

    private const string TemplateDatabase = "qep_template_coordinadora";

    private static readonly SharedServerStart<PostgreSqlContainer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    private static string TestSecretProtectionKey { get; } =
        Convert.ToBase64String(Enumerable.Range(0, 32).Select(index => (byte)index).ToArray());

    /// <summary>Quien configura y despacha en las pruebas: los dos permisos de Coordinadora y lo que hace falta para sembrar el pedido.</summary>
    public static readonly string[] ManagerPermissions =
    [
        CoordinadoraPermissions.SettingsManage,
        CoordinadoraPermissions.ShipmentManage,
        OrdersPermissions.OrderRead,
        OrdersPermissions.OrderManage,
        CustomersPermissions.CustomerRead,
        CustomersPermissions.CustomerManage,
        CustomersPermissions.ClassificationRead,
        CustomersPermissions.ClassificationManage,
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
        CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage,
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

    internal sealed record RegisteredTenant(Guid TenantId, Guid OwnerUserId);

    /// <summary>Copia de <c>SiigoApiHarness.RegisterTenantAsync</c>, en Bogotá: el owner queda con membresía activa, que es quien crea la guía.</summary>
    public static async Task<RegisteredTenant> RegisterTenantAsync(WebApplicationFactory<Program> factory)
    {
        using var bootstrap = CreateClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.CreateVersion7():N}@example.com");
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Coordinadora Test Org",
                slug = $"org-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken);
        await EnsureSuccessAsync(response);
        var registered = await response.Content.ReadFromJsonAsync<RegisteredDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        return new RegisteredTenant(registered.TenantId, registered.OwnerUserId);
    }

    /// <summary><c>coordinadora</c> no está en <c>DefaultForNewTenants</c> (P-1): se prende por SQL, como <c>siigo</c>.</summary>
    public static Task EnableCoordinadoraAsync(string connectionString, Guid tenantId) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES (@tenantId, 'coordinadora', now(), 'manual')
            ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
            """,
            ("tenantId", tenantId));

    /// <summary>
    /// Una conexión de Coordinadora creada por los servicios de Integrations (repositorio, cifrado y unidad de trabajo), sin pasar por el
    /// formulario ni el probador: las claves son sentinelas que sólo ve el doble.
    /// </summary>
    public static async Task<Guid> LinkCoordinadoraConnectionAsync(WebApplicationFactory<Program> factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var protector = services.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Coordinadora,
            tenantId,
            "Coordinadora principal",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CoordinadoraFieldKeys.Nit] = "900123456",
                [CoordinadoraFieldKeys.ClientId] = "12345",
                [CoordinadoraFieldKeys.GuidesUser] = "guias.test",
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CoordinadoraFieldKeys.ApiKey] = "coordinadora-apikey-sentinel",
                [CoordinadoraFieldKeys.ApiPassword] = "coordinadora-ags-password-sentinel",
                [CoordinadoraFieldKeys.GuidesPassword] = "coordinadora-guides-password-sentinel",
            },
            protector.Protect,
            Guid.CreateVersion7(),
            services.GetRequiredService<IClock>().UtcNow);
        services.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await services.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    /// <summary>Una ciudad que Coordinadora atiende (con <c>coordinadora_name</c>), de las que siembra Geography al arrancar.</summary>
    public static Task<Guid> ServedCityIdAsync(string connectionString) =>
        ScalarAsync<Guid>(
            connectionString,
            """
            SELECT id FROM geography.cities
            WHERE coordinadora_name IS NOT NULL AND divipola_code IS NOT NULL
            ORDER BY divipola_code
            LIMIT 1
            """);

    /// <summary>Como <c>EnsureSuccessStatusCode</c>, pero el mensaje lleva el cuerpo del problema.</summary>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri?.AbsolutePath}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        }
    }

    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    /// <summary>El <c>code</c> del problema (<c>authorization.denied</c>, <c>coordinadora.…</c>); <c>null</c> si no trae.</summary>
    public static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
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
        var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .WithCommand("-c", "max_connections=800")
            .Build();
        try
        {
            await server.StartAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            TestContext.Current.SendDiagnosticMessage(
                $"coordinadora-harness: the shared Postgres did not start ({exception.GetType().Name}: {exception.Message})");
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
                $"coordinadora-harness: could not dispose a failed Postgres container ({exception.GetType().Name})");
        }
    }

    private static async Task CreateTemplateAsync(PostgreSqlContainer server)
    {
        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{TemplateDatabase}\"");

        // El host migra al arrancar: arrancarlo una vez contra la plantilla la deja con todo, InitialCoordinadora incluida.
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

    /// <param name="coordinadora">El handler primario del cliente nombrado <c>coordinadora</c>: ninguna prueba llama a Coordinadora.</param>
    public sealed class QepApiFactory(string connectionString, FakeCoordinadoraApi? coordinadora = null) : WebApplicationFactory<Program>
    {
        public FakeCoordinadoraApi Coordinadora { get; } = coordinadora ?? new FakeCoordinadoraApi();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");

            // El mismo nombre que CoordinadoraApiClient.HttpClientName, que es interno: el cliente real queda, la red es de mentira. El del
            // probador de Integrations (integrations.coordinadora) también va al doble, aunque ninguna prueba lo ejerza.
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient("coordinadora").ConfigurePrimaryHttpMessageHandler(() => Coordinadora.CreateHandler());
                services.AddHttpClient("integrations.coordinadora").ConfigurePrimaryHttpMessageHandler(() => Coordinadora.CreateHandler());
            });

            builder.UseSetting(
                "ConnectionStrings:QepDatabase",
                new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = HostMaxPoolSize }.ConnectionString);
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
            builder.UseSetting("Messaging:Workers:DeliveryPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:MediaPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:CampaignPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:ScheduledPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:PurgeIntervalHours", "24");
            builder.UseSetting("Invoicing:Batches:PollSeconds", "3600");
            // La conexión guarda las claves cifradas: sin llave, LinkCoordinadoraConnectionAsync no puede crearla.
            builder.UseSetting("Integrations:SecretProtection:ActiveKeyId", "test");
            builder.UseSetting("Integrations:SecretProtection:Keys:test", TestSecretProtectionKey);
            builder.UseSetting("Integrations:SecretProtection:Keys:k1", string.Empty);
            // Fijadas, nunca las de producción ni las de los user-secrets: el host las valida al arrancar (ValidateOnStart).
            builder.UseSetting("Coordinadora:AgsUrl", "https://ags.coordinadora.test/ags/1.5/server.php");
            builder.UseSetting("Coordinadora:GuidesUrl", "https://guias.coordinadora.test/ws/guias/1.6/server.php");
            builder.UseSetting("Coordinadora:GuidesNamespace", string.Empty);
        }
    }

    private sealed record RegisteredDto(Guid TenantId, Guid OwnerUserId);
}
