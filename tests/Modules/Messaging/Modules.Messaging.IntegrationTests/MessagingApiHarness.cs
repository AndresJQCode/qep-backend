using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

// The connection budget below (max_connections=900) only holds for a bounded number of live hosts, and xUnit runs one class
// per logical processor by default. Each host keeps about 17-24 pooled connections idle, one per worker that ticked, so on a
// 32-thread machine 32 hosts sat at ~530 idle connections, and the bursts on top hit 53300 (too many clients). An arrange
// that fails that way used to leak its host and snowball. Fixed here so the suite does not depend on the machine's core count.
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Messaging.IntegrationTests.MessagingApiHarness.MaxParallelThreads)]

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Lo que comparten las pruebas de Messaging (spec 2026-10-09), copia de <c>IntegrationsApiHarness</c>:
/// contenedor compartido, plantilla migrada, una base por prueba y un host que fija todas sus claves
/// —incluidos los centinelas de Meta— con <c>UseSetting</c>; nunca las hereda de los user-secrets de
/// quien corre las pruebas (memoria «user-secrets rompen las pruebas de integración»).
/// </summary>
internal static class MessagingApiHarness
{
    /// <summary>Las pruebas que corren a la vez (<c>CollectionBehavior</c>, arriba) y el cupo del pool.</summary>
    public const int MaxParallelThreads = 16;

    /// <summary>Los hosts propios vivos a la vez (<see cref="OwnHostSlots"/>): cada base propia toma un cupo mientras vive. Con 16
    /// hilos eran hasta 16 arranques simultáneos de un host con todos sus workers, y las pruebas de host propio vencían el
    /// <c>HttpClient</c> de 100 s (suite del 2026-12-28, tarjeta 922). Los pares del pool no lo toman. Ninguna prueba ni fixture
    /// guarda una base propia y pide otra: la que lo haga puede esperar un cupo que no vuelve. El cupo cuenta bases, no hosts: una
    /// prueba que deriva el host con <c>WithWebHostBuilder</c> puede tener dos hosts sobre la misma.</summary>
    public const int OwnHostCapacity = 4;

    /// <summary>Las conexiones de un host propio en el peor caso: 45 a 47 medidas al arrancar (2026-11-30), con un pool de Npgsql
    /// sin un tope menor (los inicializadores de cada módulo corren a la vez y lo dejan lleno hasta que el host se cierra).</summary>
    public const int OwnHostConnections = 48;

    /// <summary>La cadena con la que el host se conecta: la de la base con <c>MaxPoolSize</c> en 80. La cadena del par del pool es la
    /// de la base (la usan las pruebas); ésta la suelta aparte <see cref="MessagingTestPool"/> al devolver el par.</summary>
    public static string HostConnectionString(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = 80 }.ConnectionString;

    /// <summary>Centinelas inventados: una prueba de fugas los persigue por respuestas y logs.</summary>
    public const string TestAppSecret = "meta-app-secret-SENTINEL-m1";

    public const string TestVerifyToken = "meta-verify-token-SENTINEL-m2-0123456789abcdef";

    public const string SentinelMetaAccessToken = "meta-access-token-SENTINEL-m3";

    public const string MetaAppId = "100200300";

    public const string MetaConfigId = "400500600";

    /// <summary>El nombre del cliente de Graph de Integrations (<c>MetaGraphClient.HttpClientName</c>, que
    /// es internal de su módulo).</summary>
    public const string IntegrationsGraphClientName = "integrations.meta-graph";

    public const string MessagingGraphClientName = "messaging.meta-graph";

    /// <summary>La subida de la nota de voz va por su propio cliente (30 s); sin interceptarlo, la prueba saldría a Meta.</summary>
    public const string MessagingGraphUploadClientName = "messaging.meta-graph-upload";

    /// <summary>La subida de imágenes y documentos del asesor (hasta 100 MB, 5 minutos) tiene su propio cliente.</summary>
    public const string MessagingGraphMediaClientName = "messaging.meta-graph-media";

    public const string WebhookUrl = "/api/webhooks/whatsapp";

    /// <summary>Spec 2026-10-14 §5.1: el webhook de Instagram, con su propia ruta.</summary>
    public const string InstagramWebhookUrl = "/api/webhooks/instagram";

    /// <summary>Centinelas del caso de uso Instagram (V-1 cerrada: claves propias). El secreto firma el webhook de Instagram.</summary>
    public const string InstagramAppId = "700800900";

    public const string TestInstagramAppSecret = "ig-app-secret-SENTINEL-m4";

    public const string SentinelInstagramAccessToken = "ig-access-token-SENTINEL-m5";

    /// <summary>El cliente de Graph de Instagram de Messaging y el de descarga de medios por URL.</summary>
    public const string MessagingInstagramClientName = "messaging.instagram-graph";

    public const string MessagingInstagramDownloadClientName = "messaging.instagram-download";

    /// <summary>La llave con la que el host cifra los tokens de las conexiones. Calculada, no escrita.</summary>
    public static string TestSecretProtectionKey { get; } =
        Convert.ToBase64String(Enumerable.Range(0, 32).Select(index => (byte)index).ToArray());

    public static readonly string[] ReadPermissions = [MessagingPermissions.ConversationRead];

    public static readonly string[] ManagePermissions =
        [MessagingPermissions.ConversationRead, MessagingPermissions.ConversationManage];

    /// <summary>Spec 2026-10-11 §6.4: sólo el admin de fábrica; ni la bandeja ni el asesor llevan este permiso.</summary>
    public static readonly string[] CampaignPermissions = [MessagingPermissions.CampaignManage];

    /// <summary>Spec 2026-10-14 D-T5: sólo el admin de fábrica gestiona plantillas.</summary>
    public static readonly string[] TemplatePermissions = [MessagingPermissions.TemplateManage];

    /// <summary>Spec 2026-10-21 D-H8: leer y gestionar los horarios de atención.</summary>
    public static readonly string[] BusinessHoursPermissions = [MessagingPermissions.ConversationRead, MessagingPermissions.BusinessHoursManage];

    public static string BusinessHoursUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/messaging/business-hours";

    /// <summary>Spec 2026-12-06 D3: leer y gestionar los equipos de la bandeja.</summary>
    public static readonly string[] TeamPermissions = [MessagingPermissions.ConversationRead, MessagingPermissions.TeamManage];

    public static string TeamsUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/messaging/teams";

    public static string ConversationsUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/messaging/conversations";

    public static string ConversationUrl(Guid tenantId, Guid conversationId) => $"{ConversationsUrl(tenantId)}/{conversationId}";

    public static string MessagesUrl(Guid tenantId, Guid conversationId) => $"{ConversationUrl(tenantId, conversationId)}/messages";

    public static string SearchUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/messaging/messages/search";

    public static string MediaUrl(Guid tenantId, Guid messageId) => $"/api/v1/tenants/{tenantId}/messaging/media/{messageId}";

    public static string AssigneesUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/messaging/assignees";

    public static string TemplateManagementUrl(Guid tenantId, Guid connectionId) =>
        $"/api/v1/tenants/{tenantId}/messaging/connections/{connectionId}/template-management";

    private const string TemplateDatabase = "qep_template_messaging";

    // La espera es larga a propósito: un cupo vuelve cuando termina una prueba de host propio (segundos o un par de minutos), y
    // vencerla sólo dice que alguien no dispuso su base.
    private static readonly OwnHostSlots OwnHosts = new(OwnHostCapacity, TimeSpan.FromMinutes(15));

    // Un solo contenedor por ensamblado, con una plantilla ya migrada: cada prueba clona la plantilla
    // (CREATE DATABASE … TEMPLATE) y su host sólo comprueba que no hay migraciones pendientes.
    // El servidor arrancado, o la falla que no es pasajera, una vez por ensamblado (SharedServerStart, tests/Shared): un
    // transitorio de Docker se reintenta y una plantilla rota hace fallar al instante a todas las pruebas, no de a una.
    private static readonly SharedServerStart<TestServer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    /// <summary>Una base limpia y migrada para esta prueba, para un host propio: toma un cupo de <see cref="OwnHostCapacity"/> hasta
    /// que se borra en <c>DisposeAsync</c>.</summary>
    public static async Task<TestDatabase> StartDatabaseAsync()
    {
        var slot = await OwnHosts.AcquireAsync(TestContext.Current.CancellationToken);
        try
        {
            var database = await CloneAsync();
            database.Slot = slot;
            return database;
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    /// <summary>La base de un par del pool (<see cref="MessagingTestPool"/>): sin cupo, porque su host no corre workers y el pool ya
    /// acota cuántos hay.</summary>
    internal static Task<TestDatabase> StartPooledDatabaseAsync() => CloneAsync();

    private static async Task<TestDatabase> CloneAsync()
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

    /// <summary>Un par base + host prestado del pool (<see cref="MessagingTestPool"/>): la forma normal de una prueba que corre con
    /// la configuración por defecto. Sus ayudantes siguen recibiendo <c>lease.Database</c> y piden el host con
    /// <see cref="FactoryFor"/>, que les da el del par. El host no corre <c>IHostedService</c> (los <c>Drain*Async</c> igual
    /// funcionan); una prueba que espera el efecto de un worker, que deriva el host (<c>WithWebHostBuilder</c>), que cambia su
    /// configuración o que deja DDL sigue con <see cref="StartDatabaseAsync"/>. El <c>Dispose()</c> del host prestado no lo cierra,
    /// pero su <c>DisposeAsync</c> sí: ninguna prueba hace <c>await using</c> sobre él, o el par se descartaría.</summary>
    public static Task<PooledLease> RentAsync() => MessagingTestPool.RentAsync();

    /// <summary>El host de las pruebas sobre <paramref name="connectionString"/>, con la configuración por defecto: el del par si la
    /// base es de un préstamo del pool, uno nuevo si no (y ese lo dispone la prueba). Un préstamo da un solo host: pedir un
    /// segundo sobre la misma base lanza, porque la prueba esperaría dos hosts y recibiría el mismo.</summary>
    public static QepApiFactory FactoryFor(string connectionString) =>
        MessagingTestPool.HandOutFactory(connectionString) ?? new QepApiFactory(connectionString);

    private static Task<TestServer> SharedServerAsync() => SharedServer.GetAsync();

    private static async Task<TestServer> StartServerAsync()
    {
        // Sin Docker (QEP_TEST_POSTGRES con la cadena de admin de un servidor ya levantado) se usa ese servidor: la
        // plantilla se recrea en cada corrida para que no herede migraciones viejas.
        var server = await DockerTransientRetry.RunAsync(StartContainerOrExternalAsync);
        try
        {
            await CreateTemplateAsync(server);
        }
        catch
        {
            // La plantilla falló con el contenedor ya arriba: sin esto quedaría vivo y el siguiente intento levantaría otro.
            if (server.Container is { } container)
            {
                await DisposeQuietlyAsync(container);
            }

            throw;
        }

        return server;
    }

    private static async Task CreateTemplateAsync(TestServer server)
    {
        if (server.Container is null)
        {
            await ExecuteAdminAsync(server, $"DROP DATABASE IF EXISTS \"{TemplateDatabase}\" WITH (FORCE)");
        }

        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{TemplateDatabase}\"");

        // El host migra al arrancar: arrancarlo una vez contra la plantilla la deja con todo.
        var templateConnectionString = ConnectionStringFor(server, TemplateDatabase);
        using (var factory = new QepApiFactory(templateConnectionString))
        using (factory.CreateClient())
        {
        }

        // Una conexión viva a la plantilla haría fallar todos los clones.
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync(server, $"ALTER DATABASE \"{TemplateDatabase}\" WITH ALLOW_CONNECTIONS false");
    }

    /// <summary>El servidor de las pruebas: el contenedor de Testcontainers o, con <c>QEP_TEST_POSTGRES</c> (la cadena
    /// de conexión de administración de un PostgreSQL ya levantado, con permiso de crear bases), ese servidor, para
    /// correr la suite donde no hay Docker. <see cref="Container"/> es <c>null</c> en el segundo caso.</summary>
    internal sealed record TestServer(string AdminConnectionString, PostgreSqlContainer? Container);

    private static async Task<TestServer> StartContainerOrExternalAsync()
    {
        if (Environment.GetEnvironmentVariable("QEP_TEST_POSTGRES") is { Length: > 0 } external)
        {
            return new TestServer(external, null);
        }

        // Sin el token de una prueba: el servidor es de todas, y cancelar la primera no puede
        // dejar a las demás sin base.
        var container = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            // Con la suite completa xUnit corre las clases en paralelo, cada una con su base, su host y su
            // pool de Npgsql, más los 64 INSERT concurrentes de la prueba de carga y los workers: el límite
            // por defecto (100) se agota y la API responde 500 con 53300 (too many clients). Con las campañas (E3) cada host suma
            // los envíos en paralelo del worker, y la prueba de dos pods levanta tres: 800 deja margen a la suite entera.
            // That margin assumes the class parallelism capped at the top of this file (MaxParallelThreads).
            // fsync, synchronous_commit y full_page_writes apagados: la base es desechable y lo que se mide es la lógica,
            // no la durabilidad.
            .WithCommand(
                "-c", "max_connections=900",
                "-c", "fsync=off",
                "-c", "synchronous_commit=off",
                "-c", "full_page_writes=off")
            .Build();
        try
        {
            await container.StartWithCleanPoolAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            // Un intento: el contenedor que no llegó a estar listo se dispone antes de lanzar, para que el reintento no deje otro vivo.
            TestContext.Current.SendDiagnosticMessage(
                $"messaging-harness: the shared Postgres did not start ({exception.GetType().Name}: {exception.Message})");
            await DisposeQuietlyAsync(container);
            throw;
        }

        return new TestServer(container.GetConnectionString(), container);
    }

    private static async Task DisposeQuietlyAsync(PostgreSqlContainer container)
    {
        try
        {
            await container.DisposeAsync();
        }
#pragma warning disable CA1031 // El contenedor ya falló: la excepción que importa es la del arranque, no la de su cierre.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TestContext.Current.SendDiagnosticMessage(
                $"messaging-harness: could not dispose a failed Postgres container ({exception.GetType().Name})");
        }
    }

    private static string ConnectionStringFor(TestServer server, string database) =>
        new NpgsqlConnectionStringBuilder(server.AdminConnectionString) { Database = database }.ConnectionString;

    private static async Task ExecuteAdminAsync(TestServer server, string sql)
    {
        // Contra la base "qep" del contenedor, nunca contra la plantilla ni contra la de una prueba.
        await using var connection = new NpgsqlConnection(server.AdminConnectionString);
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    // Every started host, with the database it points at. Most tests build their host in an arrange helper and take ownership
    // only after it returns, so an arrange that throws leaves the host running; its workers would then poll the database
    // dropped below, fail on every tick and log the exception, and with enough leaked hosts that logging starved the thread
    // pool and stalled the whole suite. The database stops its hosts before it drops.
    private static readonly ConcurrentDictionary<QepApiFactory, string> StartedHosts = new();

    /// <summary>La base de una prueba.</summary>
    public sealed class TestDatabase(TestServer server, string name) : IAsyncDisposable
    {
        public string GetConnectionString() => ConnectionStringFor(server, name);

        /// <summary>La base de un par del pool (<see cref="MessagingTestPool"/>): la borra el pool al descartar el par, nunca la
        /// prueba, así que <see cref="DisposeAsync"/> no hace nada.</summary>
        internal bool OwnedByPool { get; set; }

        /// <summary>El cupo de host propio que tomó la base (<see cref="OwnHostSlots"/>); se suelta al borrarla.</summary>
        internal IDisposable? Slot { get; set; }

        public async ValueTask DisposeAsync()
        {
            if (OwnedByPool)
            {
                return;
            }

            try
            {
                foreach (var host in StartedHosts.Where(entry => entry.Value == name).Select(entry => entry.Key).ToList())
                {
                    await host.DisposeAsync();
                }

                NpgsqlConnection.ClearPool(new NpgsqlConnection(GetConnectionString()));
                // FORCE: un worker del host que todavía no soltó su conexión no puede dejar la base viva.
                await ExecuteAdminAsync(server, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            }
            finally
            {
                // También si falla el cierre de un host: un cupo que no vuelve deja esperando a las demás pruebas.
                Slot?.Dispose();
            }
        }
    }

    /// <param name="pooled">
    /// El host de un par del pool (<see cref="MessagingTestPool"/>): sin <c>IHostedService</c>, con los workers que las pruebas drenan a mano creados aparte (<see cref="Worker{T}"/>), y dueño
    /// del pool: el <c>Dispose()</c> de una prueba (<c>using var host = f.Factory</c>, el <c>Dispose</c> de un fixture) no lo cierra;
    /// sólo el <c>DisposeAsync</c> del pool.
    /// </param>
    public sealed class QepApiFactory(
        string connectionString, bool enqueueAutomation = false, Guid? operatorTenantId = null, bool pooled = false)
        : WebApplicationFactory<Program>
    {
        private readonly ConcurrentDictionary<Type, Microsoft.Extensions.Hosting.IHostedService> _workers = new();
        private int _handedOut;
        private bool _disposingAsync;

        /// <summary>Lo que sale hacia Graph —desde Integrations y desde Messaging— lo ve este handler.</summary>
        public FakeMetaGraphHandler MetaHandler { get; } = new();

        /// <summary>Spec 2026-11-17: la imagen del encabezado de plantilla no pasa por Storage ni por R2 en estas pruebas.</summary>
        public FakeTemplateImageStore TemplateImages { get; } = new();

        internal bool Pooled => pooled;

        /// <summary>El worker <typeparamref name="T"/> para drenarlo a mano (<c>DrainAsync</c>). En un host propio es el
        /// <c>IHostedService</c> registrado; en uno del pool, que no los registra, una instancia creada con los servicios del host,
        /// la misma durante todo el préstamo y nueva en el siguiente (<see cref="ResetTestDoubles"/>): un worker guarda estado entre
        /// pasadas (<c>ScheduledMessageWorker</c> recuerda su última purga).</summary>
        internal T Worker<T>()
            where T : class, Microsoft.Extensions.Hosting.IHostedService =>
            pooled
                ? (T)_workers.GetOrAdd(typeof(T), _ => ActivatorUtilities.CreateInstance<T>(Services))
                : Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<T>().Single();

        /// <summary>Lo entrega <see cref="FactoryFor"/> una vez por préstamo: <c>false</c> si ya lo entregó.</summary>
        internal bool TryHandOut() => Interlocked.Exchange(ref _handedOut, 1) == 0;

        /// <summary>Deja los dobles y los workers como recién creados, para el préstamo siguiente del mismo par: sin esto, la prueba
        /// siguiente vería las requests, las reglas o la falla que armó la anterior.</summary>
        internal void ResetTestDoubles()
        {
            MetaHandler.Clear();
            TemplateImages.Clear();
            foreach (var worker in _workers.Values)
            {
                (worker as IDisposable)?.Dispose();
            }

            _workers.Clear();
            Volatile.Write(ref _handedOut, 0);
        }

        public override async ValueTask DisposeAsync()
        {
            _disposingAsync = true;
            StartedHosts.TryRemove(this, out _);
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
            // Runs when the host is first built, so only a host that can be running is tracked.
            StartedHosts.TryAdd(this, new NpgsqlConnectionStringBuilder(connectionString).Database!);
            builder.UseEnvironment("Development");
            // Siempre fijado, aunque no se pida: un valor en los user-secrets de quien corre las pruebas convertiría en operador
            // a un tenant ajeno (mismo criterio que ShopifyApiHarness). Cambia el comportamiento de las pruebas de Messaging que
            // no lo piden: antes heredaban la clave de la configuración local y ahora corren con operador vacío (decisión de la revisión).
            builder.UseSetting("Platform:OperatorTenantId", operatorTenantId?.ToString() ?? string.Empty);
            // Sin vigilar archivos de configuración: cada host dejaba vivo el FileSystemWatcher de los user-secrets (nadie dispone el
            // PhysicalFileProvider que crea FileConfigurationSource.ResolveFileProvider), y en macOS un proceso admite 512 streams de
            // FSEvents. Pasados ~512 hosts, el siguiente entraba en un bucle de recarga dentro de WebApplication.CreateBuilder y la
            // prueba moría a los 5 minutos con «Timed out waiting for the entry point to build the IHost». WebApplicationFactory pasa
            // los UseSetting como argumentos de línea de comandos, así que CreateBuilder lo lee antes de agregar los archivos.
            builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
            // Pool acotado sólo en pruebas: un host no puede acaparar las conexiones del contenedor compartido.
            builder.UseSetting("ConnectionStrings:QepDatabase", HostConnectionString(connectionString));
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            // An empty endpoint does not turn the export off: QepObservability always registers the OTLP exporters, which fall back to
            // localhost:4317. Nothing listens there, so every host spent ~8 s of its dispose flushing traces and metrics into a refused
            // connection (80% of a typical test), while each live host's listeners also processed every other host's activities and
            // instruments, which are process-wide. No test here reads the SDK; the metric tests use their own MeterListener.
            builder.UseSetting("OTEL_SDK_DISABLED", "true");
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijados, nunca heredados (mismo criterio que IntegrationsApiHarness).
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting("Seed:ExportLoad:Quotations", "0");
            builder.UseSetting("Entitlements:GrantDefaultModulesOnSignup", "true");
            builder.UseSetting("Integrations:SecretProtection:ActiveKeyId", "test");
            builder.UseSetting("Integrations:SecretProtection:Keys:test", TestSecretProtectionKey);
            builder.UseSetting("Integrations:SecretProtection:Keys:k1", string.Empty);
            builder.UseSetting("Integrations:Zenvia:BaseUrl", "https://zenvia.test");
            // Spec 2026-10-09 §9: las cinco de Meta:App, con centinelas.
            builder.UseSetting("Meta:App:AppId", MetaAppId);
            builder.UseSetting("Meta:App:ConfigId", MetaConfigId);
            builder.UseSetting("Meta:App:GraphApiVersion", "v24.0");
            builder.UseSetting("Meta:App:AppSecret", TestAppSecret);
            builder.UseSetting("Meta:App:WebhookVerifyToken", TestVerifyToken);
            // Spec 2026-10-14 §9: el caso de uso Instagram, con centinelas propios.
            builder.UseSetting("Meta:Instagram:AppId", InstagramAppId);
            builder.UseSetting("Meta:Instagram:AppSecret", TestInstagramAppSecret);
            builder.UseSetting("Meta:Instagram:GraphApiVersion", "v24.0");
            builder.UseSetting("Meta:Instagram:AllowedRedirectOrigins:0", "https://qep.qcode.co");
            // Los workers no corren solos durante una prueba: la prueba llama DrainAsync.
            builder.UseSetting("Messaging:Workers:DeliveryPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:MediaPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:CampaignPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:ScheduledPollSeconds", "3600");
            builder.UseSetting("Messaging:Workers:PurgeIntervalHours", "24");
            // Spec 2026-10-21 D-M1: prendido por defecto en el host desde que el motor existe; acá se fija siempre y sólo las pruebas de la
            // cola lo prenden, para que el resto no deje filas en automation_inbox.
            builder.UseSetting("Messaging:Automation:Enqueue", enqueueAutomation ? "true" : "false");
            // El worker del motor de Automations tampoco corre solo: reclamaría las filas que las pruebas de la cola inspeccionan.
            builder.UseSetting("Automations:Workers:InboxPollSeconds", "3600");

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMessagingTemplateImageStore>();
                services.AddSingleton<IMessagingTemplateImageStore>(TemplateImages);
                services.AddHttpClient(IntegrationsGraphClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => MetaHandler);
                services.AddHttpClient(MessagingGraphClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => MetaHandler);
                services.AddHttpClient(MessagingGraphUploadClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => MetaHandler);
                services.AddHttpClient(MessagingGraphMediaClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => MetaHandler);
                // Instagram (spec 2026-10-14): el canal de Messaging y el de Integrations contra graph.instagram.com, y la descarga de
                // medios por URL, por el mismo handler: ninguna prueba sale a Instagram ni al CDN de Meta.
                services.AddHttpClient(MessagingInstagramClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => MetaHandler);
                services.AddHttpClient(MessagingInstagramDownloadClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => MetaHandler);
                services.AddHttpClient("integrations.instagram-graph")
                    .ConfigurePrimaryHttpMessageHandler(() => MetaHandler);
                // Spec 2026-10-29: el worker de smb_app_data tampoco corre solo; su intervalo no es configuración, así que se reemplaza acá.
                services.RemoveAll<Modules.Messaging.Infrastructure.Coexistence.HistorySyncRequestSchedule>();
                services.AddSingleton(new Modules.Messaging.Infrastructure.Coexistence.HistorySyncRequestSchedule(TimeSpan.FromHours(1)));
                // Spec 2026-11-10 A-9: el worker de la purga de medios tampoco corre solo (su intervalo es fijo); las pruebas llaman al procesador.
                foreach (var descriptor in services
                    .Where(d => d.ImplementationType == typeof(Modules.Messaging.Infrastructure.CustomerDeletion.CustomerMediaPurgeWorker)).ToList())
                {
                    services.Remove(descriptor);
                }

                if (pooled)
                {
                    // Un host del pool vive todo el ensamblado y pasa de una prueba a otra: un worker reclamaría las filas de la prueba
                    // siguiente. El limitador lo libera RateLimiterRelease (tests/Shared), que no es un IHostedService.
                    foreach (var descriptor in services
                        .Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)).ToList())
                    {
                        services.Remove(descriptor);
                    }
                }
            });
        }
    }

    internal sealed record RegisteredTenant(Guid TenantId, Guid OwnerUserId, string Email);

    // Sin que la fábrica lo guarde (CreateUntrackedClient): un host del pool vive todo el ensamblado y su lista de clientes sólo
    // crecería. Mismas opciones que factory.CreateClient(); el cliente lo dispone la prueba.
    public static HttpClient CreateClient(
        WebApplicationFactory<Program> factory, Guid subjectId, Guid tenantId, params string[] permissions)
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

    /// <summary>Copia de <c>PosApiHarness.RegisterTenantAsync</c>: un tenant real, con el dueño y su
    /// membresía activa.</summary>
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
                displayName = "Messaging Test Org",
                slug = $"org-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var registered = await response.Content.ReadFromJsonAsync<RegisterTenantResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        return new RegisteredTenant(registered.TenantId, registered.OwnerUserId, email);
    }

    public static Task<Guid> OwnerMembershipIdAsync(string connectionString, RegisteredTenant tenant) =>
        ScalarAsync<Guid>(
            connectionString,
            "SELECT id FROM tenancy.memberships WHERE tenant_id = @tenantId AND user_id = @userId",
            ("tenantId", tenant.TenantId),
            ("userId", tenant.OwnerUserId));

    /// <summary>Spec 2026-10-10 §12 («Fixtures»): una membresía del tenant con un rol, escrita directo (sin invitación).
    /// <c>admin</c> y <c>advisor</c> conceden <c>messaging.conversation.manage</c>; <c>billing</c> no (P19).</summary>
    public static async Task<(Guid MembershipId, Guid UserId)> SeedMemberAsync(
        string connectionString, Guid tenantId, string displayName, string role, string state = "Active")
    {
        var membershipId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        await ExecuteAsync(connectionString,
            """
            INSERT INTO tenancy.memberships (id, user_id, tenant_id, state, roles, origin, invited_at, accepted_at, expires_at, version, created_at, updated_at, display_name)
            VALUES (@id, @userId, @tenantId, @state, ARRAY[@role]::text[], 'invitation', now(), now(), now() + interval '3 days', 1, now(), now(), @name)
            """,
            ("id", membershipId), ("userId", userId), ("tenantId", tenantId), ("state", state), ("role", role), ("name", displayName));
        return (membershipId, userId);
    }

    /// <summary><c>messaging</c> no viene con el signup (spec §6.2): se prende con su fila, como
    /// <c>PosApiHarness.EnablePosAsync</c>.</summary>
    public static Task<int> EnableMessagingAsync(string connectionString, Guid tenantId) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES (@tenantId, 'messaging', now(), 'manual')
            ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
            """,
            ("tenantId", tenantId));

    /// <summary>Una conexión whatsapp-cloud con su ruta, escrita directo por el repositorio de Integrations
    /// (sin Meta), cifrada con la llave activa del host.</summary>
    public static async Task<Guid> SeedWhatsAppConnectionAsync(
        WebApplicationFactory<Program> host, Guid tenantId, string name, string phoneNumberId, string wabaId,
        string accessToken = SentinelMetaAccessToken)
    {
        using var scope = host.Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.WhatsAppCloud,
            tenantId,
            name,
            new Dictionary<string, string>
            {
                [WhatsAppCloudFieldKeys.DisplayPhoneNumber] = "+57 300 123 4567",
                [WhatsAppCloudFieldKeys.VerifiedName] = "Prueba",
                [WhatsAppCloudFieldKeys.PhoneNumberId] = phoneNumberId,
                [WhatsAppCloudFieldKeys.WabaId] = wabaId,
                [WhatsAppCloudFieldKeys.QualityRating] = "GREEN",
            },
            new Dictionary<string, string> { [WhatsAppCloudFieldKeys.AccessToken] = accessToken },
            protector.Protect,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        scope.ServiceProvider.GetRequiredService<IConnectionRouteRepository>().Add(
            IntegrationConnectionRoute.Create(IntegrationProviders.WhatsAppCloud.Key, phoneNumberId, wabaId, tenantId, connection.Id));
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    /// <summary>Spec 2026-10-14: una conexión <c>instagram</c> con su ruta por el id de la cuenta, escrita directo por el
    /// repositorio de Integrations (sin Meta), cifrada con la llave activa del host.</summary>
    public static async Task<Guid> SeedInstagramConnectionAsync(
        WebApplicationFactory<Program> host, Guid tenantId, string name, string igUserId, string username = "origenbotanico",
        string accessToken = SentinelInstagramAccessToken)
    {
        using var scope = host.Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Instagram,
            tenantId,
            name,
            new Dictionary<string, string>
            {
                [InstagramFieldKeys.Username] = username,
                [InstagramFieldKeys.AccountName] = "Origen Botánico",
                [InstagramFieldKeys.IgUserId] = igUserId,
                [InstagramFieldKeys.TokenExpiresAt] = DateTimeOffset.UtcNow.AddDays(60).ToString("O"),
            },
            new Dictionary<string, string> { [InstagramFieldKeys.AccessToken] = accessToken },
            protector.Protect,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        scope.ServiceProvider.GetRequiredService<IConnectionRouteRepository>().Add(
            IntegrationConnectionRoute.Create(IntegrationProviders.Instagram.Key, igUserId, null, tenantId, connection.Id));
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    /// <summary>Una conversación abierta y sin mensajes, escrita por el <c>MessagingDbContext</c> del host.</summary>
    public static async Task<Guid> SeedConversationAsync(
        WebApplicationFactory<Program> host, Guid tenantId, Guid connectionId, string waId, string? profileName = "Laura")
    {
        using var scope = host.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
        var conversation = Conversation.Start(Guid.CreateVersion7(), tenantId, connectionId, waId, profileName, DateTimeOffset.UtcNow);
        dbContext.Conversations.Add(conversation);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return conversation.Id;
    }

    /// <summary>Spec 2026-10-10: una conversación con BSUID (y teléfono si se pasa), con la ventana abierta si se pasa
    /// <paramref name="lastInboundAt"/>, como la dejaría la ingesta.</summary>
    public static async Task<Guid> SeedBsuidConversationAsync(
        WebApplicationFactory<Program> host, string connectionString, Guid tenantId, Guid connectionId, string userId, string? waId, DateTimeOffset? lastInboundAt = null)
    {
        Guid id;
        using (var scope = host.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
            var conversation = Conversation.StartWithUserId(Guid.CreateVersion7(), tenantId, connectionId, userId, waId, "Laura", DateTimeOffset.UtcNow);
            dbContext.Conversations.Add(conversation);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
            id = conversation.Id;
        }

        if (lastInboundAt is { } at)
        {
            await ExecuteAsync(connectionString,
                "UPDATE messaging.conversations SET last_inbound_at = @at, last_inbound_wamid = 'wamid.seed' WHERE id = @id",
                ("at", at.ToUniversalTime()), ("id", id));
        }

        return id;
    }

    /// <summary>Un cliente de QEP creado por HTTP, con el cuerpo mínimo de <c>CustomersApiHarness.NewCustomerBody</c>
    /// (colombiano, ciudad DIVIPOLA real y una clasificación nueva). Customers calcula <c>phone_e164</c> al
    /// crear, que es lo que Messaging empareja (spec 2026-10-09 §6.5). Devuelve el <c>id</c>.</summary>
    public static async Task<Guid> CreateCustomerAsync(
        WebApplicationFactory<Program> factory, RegisteredTenant tenant, string name, string phone)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = CreateClient(
            factory, tenant.OwnerUserId, tenant.TenantId,
            "customers.customer.read", "customers.customer.manage", "customers.classification.read", "customers.classification.manage");

        var departments = await client.GetFromJsonAsync<List<GeographyItemDto>>("/api/v1/departments", ct);
        Assert.NotNull(departments);
        Guid? cityId = null;
        foreach (var department in departments)
        {
            var cities = await client.GetFromJsonAsync<List<GeographyItemDto>>($"/api/v1/cities?departmentId={department.Id}", ct);
            if (cities is { Count: > 0 })
            {
                cityId = cities[0].Id;
                break;
            }
        }

        Assert.NotNull(cityId);
        var customersUrl = $"/api/v1/tenants/{tenant.TenantId}/customers";
        var classificationResponse = await client.PostAsJsonAsync($"{customersUrl}/classifications", new { name = "Mediano", prefix = "CLI" }, ct);
        classificationResponse.EnsureSuccessStatusCode();
        var classification = await classificationResponse.Content.ReadFromJsonAsync<IdDto>(ct);
        Assert.NotNull(classification);

        var response = await client.PostAsJsonAsync(
            customersUrl,
            new
            {
                name,
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone,
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId,
                classificationId = classification.Id,
                withRetention = false,
                vatSurplus = false,
            },
            ct);
        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<IdDto>(ct);
        Assert.NotNull(customer);
        return customer.Id;
    }

    /// <summary>Varios clientes del mismo tenant con una sola clasificación (<see cref="CreateCustomerAsync"/> crea una por llamada y
    /// la segunda chocaría por nombre). Devuelve los ids en el orden pedido.</summary>
    public static async Task<IReadOnlyList<Guid>> CreateCustomersAsync(
        WebApplicationFactory<Program> factory, RegisteredTenant tenant, params (string Name, string Phone)[] customers)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = CreateClient(
            factory, tenant.OwnerUserId, tenant.TenantId,
            "customers.customer.read", "customers.customer.manage", "customers.classification.read", "customers.classification.manage");

        var departments = await client.GetFromJsonAsync<List<GeographyItemDto>>("/api/v1/departments", ct);
        Assert.NotNull(departments);
        Guid? cityId = null;
        foreach (var department in departments)
        {
            var cities = await client.GetFromJsonAsync<List<GeographyItemDto>>($"/api/v1/cities?departmentId={department.Id}", ct);
            if (cities is { Count: > 0 })
            {
                cityId = cities[0].Id;
                break;
            }
        }

        Assert.NotNull(cityId);
        var customersUrl = $"/api/v1/tenants/{tenant.TenantId}/customers";
        var classificationResponse = await client.PostAsJsonAsync($"{customersUrl}/classifications", new { name = "Mediano", prefix = "CLI" }, ct);
        classificationResponse.EnsureSuccessStatusCode();
        var classification = await classificationResponse.Content.ReadFromJsonAsync<IdDto>(ct);
        Assert.NotNull(classification);

        var ids = new List<Guid>();
        var number = 0;
        foreach (var (name, phone) in customers)
        {
            number++;
            var response = await client.PostAsJsonAsync(
                customersUrl,
                new
                {
                    name,
                    identificationType = "NIT",
                    identificationNumber = $"900.123.4{number:D2}-1",
                    phone,
                    email = "compras@verde.co",
                    address = "Calle 10 # 45-12",
                    country = "CO",
                    cityId,
                    classificationId = classification.Id,
                    withRetention = false,
                    vatSurplus = false,
                },
                ct);
            response.EnsureSuccessStatusCode();
            var customer = await response.Content.ReadFromJsonAsync<IdDto>(ct);
            Assert.NotNull(customer);
            ids.Add(customer.Id);
        }

        return ids;
    }

    private sealed record GeographyItemDto(Guid Id);

    private sealed record IdDto(Guid Id);

    /// <summary>La firma que Meta pone en <c>X-Hub-Signature-256</c>: HMAC-SHA256 del cuerpo con el AppSecret.</summary>
    public static string Sign(byte[] body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(TestAppSecret), body));

    /// <summary>La firma del webhook de Instagram: HMAC-SHA256 del cuerpo con el app secret del caso de uso Instagram.</summary>
    public static string SignInstagram(byte[] body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(TestInstagramAppSecret), body));

    public static async Task<HttpResponseMessage> PostInstagramWebhookAsync(HttpClient client, string json, string? signature = null)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        using var request = new HttpRequestMessage(HttpMethod.Post, InstagramWebhookUrl);
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Hub-Signature-256", signature ?? SignInstagram(bytes));
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Sin <c>X-Qep-Client</c>: el webhook está exento de CSRF por ruta.</summary>
    public static async Task<HttpResponseMessage> PostWebhookAsync(HttpClient client, string json, string? signature = null)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookUrl);
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Hub-Signature-256", signature ?? Sign(bytes));
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.TryAddWithoutValidation("X-Qep-Client", "web");
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>El <c>code</c> y las claves de <c>errors</c> de un ProblemDetails.</summary>
    public static async Task<(string? Code, string[] ErrorKeys)> ProblemAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;
        var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        var keys = root.TryGetProperty("errors", out var errors)
            ? errors.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
        return (code, keys);
    }

    /// <summary>El worker <typeparamref name="T"/> del host, para drenarlo a mano: el registrado en un host propio o uno derivado,
    /// y en uno del pool el que crea <see cref="QepApiFactory.Worker{T}"/> (el host del pool no registra workers).</summary>
    private static T WorkerOf<T>(WebApplicationFactory<Program> host)
        where T : class, Microsoft.Extensions.Hosting.IHostedService =>
        host is QepApiFactory factory
            ? factory.Worker<T>()
            : host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<T>().Single();

    /// <summary>Corre una pasada del worker de entregas (P10): reclama y procesa lo pendiente.</summary>
    public static async Task DrainDeliveriesAsync(WebApplicationFactory<Program> host)
    {
        var worker = WorkerOf<Modules.Messaging.Infrastructure.Webhook.WebhookDeliveryWorker>(host);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Spec 2026-10-29: una pasada del consumidor del evento de coexistencia.</summary>
    public static async Task DrainCoexistenceEventsAsync(WebApplicationFactory<Program> host)
    {
        var worker = WorkerOf<Modules.Messaging.Infrastructure.Coexistence.CoexistenceEventsWorker>(host);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Spec 2026-10-29: una pasada del worker que le pide a Meta los contactos y el historial (<c>smb_app_data</c>).</summary>
    public static Task DrainHistorySyncRequestsAsync(WebApplicationFactory<Program> host) =>
        DrainHistorySyncRequestsWithTokenAsync(host, TestContext.Current.CancellationToken);

    /// <summary>La misma pasada con el token que la prueba controla (p. ej., el apagado del host a mitad de una fila). Otro nombre y no
    /// una sobrecarga: con la sobrecarga, xUnit1051 marca cada llamada de un solo argumento.</summary>
    public static async Task DrainHistorySyncRequestsWithTokenAsync(WebApplicationFactory<Program> host, CancellationToken cancellationToken)
    {
        var worker = WorkerOf<Modules.Messaging.Infrastructure.Coexistence.HistorySyncRequestWorker>(host);
        await worker.DrainAsync(cancellationToken);
    }

    /// <summary>Corre una pasada de la copia de medios (§8.6, P10): reclama y copia lo pendiente.</summary>
    public static async Task DrainMediaAsync(WebApplicationFactory<Program> host)
    {
        var worker = WorkerOf<Modules.Messaging.Infrastructure.Media.MediaCopyWorker>(host);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Una pasada del worker de campañas (spec 2026-10-11 §6.3): activa, congela, envía, recupera y cierra, como un tick suyo.</summary>
    public static async Task DrainCampaignsAsync(WebApplicationFactory<Program> host)
    {
        var worker = WorkerOf<Modules.Messaging.Infrastructure.Campaigns.CampaignDispatchWorker>(host);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Spec 2026-11-09: una pasada del worker de programados (recupera, reclama, ejecuta y, si toca, purga), como un tick suyo.</summary>
    public static async Task DrainScheduledMessagesAsync(WebApplicationFactory<Program> host)
    {
        var worker = WorkerOf<Modules.Messaging.Infrastructure.ScheduledMessages.ScheduledMessageWorker>(host);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Un saliente ya guardado, como lo deja el envío (§8.3): Sent con wamid, o Failed -1 sin wamid.</summary>
    public static async Task<Guid> SeedOutboundAsync(
        string connectionString, Guid conversationId, Guid tenantId, Guid connectionId, string? wamid, short status = 1, int? failureCode = null, long occurredAtUnix = 1760000000)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(connectionString,
            """
            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, wamid, client_id, failure_code, created_at)
            VALUES (@id, @conversationId, @tenantId, @connectionId, to_timestamp(@occurredAt), 2, 1, @status, 'respuesta', @wamid, @clientId, @failureCode, now())
            """,
            ("id", id), ("conversationId", conversationId), ("tenantId", tenantId), ("connectionId", connectionId),
            ("occurredAt", occurredAtUnix), ("status", status), ("wamid", (object?)wamid ?? DBNull.Value), ("clientId", Guid.CreateVersion7()),
            ("failureCode", (object?)failureCode ?? DBNull.Value));
        await ExecuteAsync(connectionString,
            "UPDATE messaging.conversations SET last_message_id = @id, last_message_direction = 2, last_message_kind = 1, last_message_status = @status, last_message_at = to_timestamp(@occurredAt), last_activity_at = to_timestamp(@occurredAt) WHERE id = @conversationId",
            ("id", id), ("status", status), ("occurredAt", occurredAtUnix), ("conversationId", conversationId));
        return id;
    }

    /// <summary>Corre una pasada de la purga de entregas (P10).</summary>
    public static async Task DrainPurgeAsync(WebApplicationFactory<Program> host)
    {
        var worker = WorkerOf<Modules.Messaging.Infrastructure.Webhook.WebhookPurgeWorker>(host);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Spec 2026-10-16 §3.1: responder manda el acuse de leído por la misma ruta de Graph que el envío (<c>/{número}/messages</c>
    /// en WhatsApp, <c>/{cuenta}/messages</c> en Instagram). Las pruebas que cuentan envíos lo descartan con esto.</summary>
    public static bool IsReadReceipt(MetaRequest request) =>
        request.Body is { } body
        && (body.Contains("\"status\":\"read\"", StringComparison.Ordinal) || body.Contains("\"sender_action\":\"mark_seen\"", StringComparison.Ordinal));

    public static Task<long> CountAsync(string connectionString, string sql, params (string Name, object Value)[] parameters) =>
        ScalarAsync<long>(connectionString, sql, parameters);

    public static async Task<T> ScalarAsync<T>(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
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

    public static async Task<int> ExecuteAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Spec 2026-10-21: deja la conversación abierta y sin asesor con el asistente activo (el motor de bots llega después). Desde
    /// <c>CK_conversations_automation_bot</c> (spec 2026-10-29 §4.4) una conversación activa necesita su chatbot y su tipo de bot.</summary>
    public static async Task ActivateAutomationAsync(string connectionString, Guid conversationId, Guid chatbotId) =>
        Assert.Equal(1, await ExecuteAsync(
            connectionString,
            "UPDATE messaging.conversations SET automation_status='Active', automation_started_at=now(), automation_chatbot_id=@chatbotId, automation_bot_kind=1, version=version+1, updated_at=now() WHERE id=@id AND status='Open' AND assigned_member_id IS NULL",
            ("id", conversationId), ("chatbotId", chatbotId)));

    /// <summary>Un proveedor de logs más: LoggerFactory recibe todos los ILoggerProvider registrados.</summary>
    public static WebApplicationFactory<Program> WithCapturedLogs(
        this WebApplicationFactory<Program> factory, CapturedLogs logs) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<ILoggerProvider>(logs)));

    /// <summary>P10: un reloj que la prueba mueve. <c>IClock</c> es scoped en <c>AddQepPlatform</c>, así que el
    /// reemplazo va por <c>ConfigureTestServices</c>, que corre después del registro del host.</summary>
    public static WebApplicationFactory<Program> WithTestClock(
        this WebApplicationFactory<Program> factory, TestClock clock) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(clock);
        }));

    // API externa (spec 2026-10-30 §5.2).
    public const string ExternalConnectionsUrl = "/api/v1/external/whatsapp/connections";

    public const string ExternalMessagesUrl = "/api/v1/external/whatsapp/messages";

    public static string ExternalTemplatesUrl(Guid connectionId) => $"{ExternalConnectionsUrl}/{connectionId}/templates";

    /// <summary><c>developer</c> no viene con el signup: se prende con su fila, como <see cref="EnableMessagingAsync"/>.</summary>
    public static Task<int> EnableDeveloperAsync(string connectionString, Guid tenantId) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES (@tenantId, 'developer', now(), 'manual')
            ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
            """,
            ("tenantId", tenantId));

    /// <summary>Una clave de API escrita directo, con el material que genera el dominio. Devuelve la clave completa: es la única vez
    /// que existe fuera de la memoria de la prueba.</summary>
    public static async Task<(Guid Id, string Plaintext)> SeedApiKeyAsync(
        string connectionString,
        Guid tenantId,
        Guid memberId,
        string[] scopes,
        Guid[]? connectionIds = null,
        DateTimeOffset? expiresAt = null,
        string name = "ERP Contable")
    {
        var material = Modules.ApiAccess.Domain.ApiKeyMaterial.Generate();
        var id = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO api_access.api_keys
                (id, tenant_id, name, key_prefix, secret_hash, scopes, connection_ids, expires_at, created_at, created_by_member_id, version)
            VALUES
                (@id, @tenantId, @name, @prefix, @hash, @scopes, @connections, @expiresAt, now(), @memberId, 1)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenantId", tenantId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("prefix", material.Prefix);
        command.Parameters.AddWithValue("hash", material.SecretHash);
        command.Parameters.AddWithValue("memberId", memberId);
        command.Parameters.AddWithValue("scopes", scopes);
        command.Parameters.Add(new NpgsqlParameter("connections", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid)
        {
            Value = connectionIds is null ? DBNull.Value : connectionIds,
        });
        command.Parameters.Add(new NpgsqlParameter("expiresAt", NpgsqlTypes.NpgsqlDbType.TimestampTz)
        {
            Value = expiresAt is null ? DBNull.Value : expiresAt.Value,
        });
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return (id, material.Plaintext);
    }

    /// <summary>Un cliente que llama como un sistema externo: solo <c>X-Api-Key</c> (si se da), ningún header <c>X-*</c> del stub.</summary>
    public static HttpClient CreateExternalClient(WebApplicationFactory<Program> factory, string? plaintext)
    {
        var client = factory.CreateUntrackedClient();
        if (plaintext is not null)
        {
            client.DefaultRequestHeaders.Add("X-Api-Key", plaintext);
        }

        return client;
    }

    /// <summary>El emisor que valida el host cuando no se fija <c>Authentication:Authority</c>.</summary>
    public const string GoogleIssuer = "https://accounts.google.com";

    /// <summary>
    /// Un id token con forma de Google firmado con <paramref name="signingKey"/>, la clave que el host recibe por
    /// <c>Authentication:TestSigningKey</c>. Copia de <c>RealAuthenticationApiTests.IssueGoogleIdToken</c>: cada ensamblado
    /// de pruebas tiene la suya.
    /// </summary>
    public static string IssueGoogleIdToken(byte[] signingKey, string audience, string subject, string email)
    {
        var credentials = new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer: GoogleIssuer,
            audience: audience,
            claims:
            [
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("email_verified", "true"),
            ],
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(30),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Auth real con el stub apagado, como corre producción (copia de <c>ShopifyApiHarness.WithRealAuthentication</c>).</summary>
    public static WebApplicationFactory<Program> WithRealAuthentication(this WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:UseDevelopmentStub", "false");
            builder.UseSetting("Authentication:Audience", RealAuthenticationAudience);
        });

    /// <summary>La audiencia que fija <see cref="WithRealAuthentication"/>; un id token de prueba la tiene que llevar.</summary>
    public const string RealAuthenticationAudience = "qep-messaging-tests";

    private sealed record RegisterTenantResponseDto(Guid TenantId, Guid OwnerUserId);
}

internal sealed class TestClock : IClock
{
    public DateTimeOffset UtcNow { get; set; }
}

/// <summary>Todo lo que se registra, ya formateado y con la excepción entera.</summary>
internal sealed class CapturedLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _entries = new();
    private readonly ConcurrentQueue<string> _categories = new();
    private readonly ConcurrentQueue<LogLevel> _levels = new();

    public IReadOnlyCollection<string> Entries => _entries;

    public IReadOnlyCollection<string> Categories => _categories;

    /// <summary>El nivel de cada entrada: el control positivo de que el host de verdad registra desde Trace.</summary>
    public IReadOnlyCollection<LogLevel> Levels => _levels;

    public string AllText => string.Join('\n', _entries);

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries, _categories, _levels);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(
        string categoryName, ConcurrentQueue<string> entries, ConcurrentQueue<string> categories, ConcurrentQueue<LogLevel> levels) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            categories.Enqueue(categoryName);
            levels.Enqueue(logLevel);
            entries.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : "\n" + exception));
        }
    }
}
