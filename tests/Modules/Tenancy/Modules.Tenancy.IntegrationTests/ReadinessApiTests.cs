using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Qep.Testing;
using Testcontainers.PostgreSql;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// La readiness del pod mira la base; la liveness no (plan 2026-09-24, tarea 1). Con dos réplicas,
/// un pod que perdió la conexión tiene que salir del Service sin que Kubernetes lo reinicie.
/// </summary>
/// <remarks>
/// El caso 503 apaga la base <b>después</b> de arrancar la app: sin base, el arranque ni siquiera
/// llega a mapear endpoints, porque corre las migraciones antes de <c>RunAsync</c>.
/// </remarks>
public sealed class ReadinessApiTests
{
    [Fact]
    public async Task ReadyRespondsOkWhileTheDatabaseIsUp()
    {
        await using var database = await TenancyTestDatabase.StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ReadyRespondsServiceUnavailableWhenTheDatabaseGoesDownButLiveStaysOk()
    {
        // Contenedor propio, no el servidor compartido: la prueba lo apaga.
        await using var database = await StartOwnContainerAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = factory.CreateClient();

        await database.StopAsync(TestContext.Current.CancellationToken);

        using var ready = await client.GetAsync(
            new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);
        using var live = await client.GetAsync(
            new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        // Si la liveness dependiera de la base, esta caída reiniciaría todos los pods en cadena.
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    // Valkey no entra a /health/ready (spec 2026-11-13, D-1): con las áreas prendidas y nadie escuchando en el puerto,
    // el host arranca y las dos sondas responden 200. Cada área vuelve a su respaldo local.
    [Fact]
    public async Task TheHostStartsWithoutValkey()
    {
        await using var database = await TenancyTestDatabase.StartDatabaseAsync();
        using var factory = new QepApiFactory(
            database.GetConnectionString(),
            new Dictionary<string, string>
            {
                ["Valkey:Enabled"] = "true",
                ["Valkey:Areas:Presence"] = "true",
                ["Valkey:Areas:RateLimiting"] = "true",
                ["ConnectionStrings:Valkey"] = "127.0.0.1:1,connectTimeout=500",
            });
        using var client = factory.CreateClient();

        using var ready = await client.GetAsync(
            new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);
        using var live = await client.GetAsync(
            new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    // El kubelet pega a las dos sondas cada pocos segundos: si pasaran por la autenticación, la política de respaldo correría el
    // esquema ApiKey y llenaría la consola del pod de «API key rejected». Con una clave basura, el handler escribiría su log de
    // Debug: que no haya ninguno prueba que la sonda no llegó a la autenticación.
    [Fact]
    public async Task TheProbesNeverReachAuthentication()
    {
        await using var database = await TenancyTestDatabase.StartDatabaseAsync();
        var logs = new ApiKeyHandlerLogs();
        using var factory = new QepApiFactory(database.GetConnectionString(), logs: logs);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "basura");

        using var live = await client.GetAsync(
            new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync(
            new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Empty(logs.Entries);
    }

    // Sin X-Api-Key no hay credencial que rechazar: cualquier request anónimo (login, registro, la tienda) pasaba por el esquema
    // ApiKey de la política de respaldo y dejaba un «API key rejected: Missing» en Information.
    [Fact]
    public async Task AnAnonymousRequestWithoutAKeyLeavesNoApiKeyLog()
    {
        await using var database = await TenancyTestDatabase.StartDatabaseAsync();
        var logs = new ApiKeyHandlerLogs();
        using var factory = new QepApiFactory(database.GetConnectionString(), logs: logs);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            new Uri("/api/v1/version", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // El framework sí anota en Debug que el esquema no autenticó; la consola del pod muestra desde Information.
        Assert.DoesNotContain(logs.Entries, entry => !entry.StartsWith("Debug:", StringComparison.Ordinal)
            && !entry.StartsWith("Trace:", StringComparison.Ordinal));
    }

    private static async Task<PostgreSqlContainer> StartOwnContainerAsync()
    {
        var database = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .Build();
        await database.StartWithCleanPoolAsync(TestContext.Current.CancellationToken);
        return database;
    }

    /// <summary>Todo lo que escribe el handler de la clave de API, en cualquier nivel.</summary>
    private sealed class ApiKeyHandlerLogs : ILoggerProvider
    {
        private const string Category = "Bootstrapper.ApiKeys.ApiKeyAuthenticationHandler";
        private readonly ConcurrentQueue<string> _entries = new();

        public IReadOnlyCollection<string> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName == Category ? _entries : null);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string>? entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => entries is not null;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries?.Enqueue($"{logLevel}: {formatter(state, exception)}");
        }
    }

    private sealed class QepApiFactory(
        string connectionString, IReadOnlyDictionary<string, string>? settings = null, ApiKeyHandlerLogs? logs = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijado, nunca heredado: mismo criterio que TenantSettingsApiTests (SDD-CT-17).
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            foreach (var (key, value) in settings ?? new Dictionary<string, string>())
            {
                builder.UseSetting(key, value);
            }

            if (logs is not null)
            {
                // Regla propia del proveedor, en Trace: la configuración del host filtraría el Debug antes de que llegue.
                builder.ConfigureTestServices(services => services
                    .AddSingleton<ILoggerProvider>(logs)
                    .AddLogging(logging => logging.AddFilter<ApiKeyHandlerLogs>(null, LogLevel.Trace)));
            }
        }
    }
}
