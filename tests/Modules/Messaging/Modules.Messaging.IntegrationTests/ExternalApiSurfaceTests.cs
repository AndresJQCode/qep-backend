using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Messaging.Application;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-10-30 §6.1: lo que rodea a la API externa sin ser su lógica: la exención de CSRF, los dos límites de tasa y qué
/// fallas dejan fila en <c>platform.request_failures</c>. Todo con el stub apagado, porque en modo stub el middleware de CSRF ni
/// se registra. Aún no hay un <c>POST</c> real bajo <c>/api/v1/external/</c> (llega con el envío): las pruebas montan uno de
/// sonda sobre el mismo grupo, para ejercer la tubería de producción y no una copia.
/// </summary>
public sealed class ExternalApiSurfaceTests
{
    private const string ProbeUrl = "/api/v1/external/probe";

    private const string InternalInvalidUrl = "/api/v1/probe/invalid";

    private const string InventedKey = "qep_abcd1234_inventada" + "0000000000000000000000000000000000";

    private static readonly string[] SendScope = [MessagingScopes.TemplatesSend];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(WebApplicationFactory<Program> Factory, string ConnectionString, Guid TenantId, Guid MemberId);

    private static async Task<Fixture> ArrangeAsync(
        TestDatabase database, int? perKey = null, int? perIp = null, string? valkey = null)
    {
        var connectionString = database.GetConnectionString();
        var seeding = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(seeding);
        await EnableDeveloperAsync(connectionString, tenant.TenantId);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var member = await OwnerMembershipIdAsync(connectionString, tenant);
        // Una sola instancia para los dos hosts: ConfigureTestServices corre una vez por cada host que se construye (el segundo
        // WithWebHostBuilder repite la cadena), así que calcular el minuto dentro de la lambda daría a cada host su propia ventana si el
        // minuto cambia entre el arranque de uno y el del otro, y las claves de Valkey diferirían.
        var windowClock = valkey is null ? null : StartOfAMinute();
        var factory = seeding.WithRealAuthentication().WithWebHostBuilder(builder =>
        {
            if (perKey is { } key)
            {
                builder.UseSetting("ApiAccess:RateLimit:PerKeyPerMinute", key.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            if (perIp is { } ip)
            {
                builder.UseSetting("ApiAccess:RateLimit:PerIpPerMinute", ip.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            // Con UseSetting y no con ConfigureAppConfiguration: AddQepValkey decide qué registra al armar el contenedor.
            if (valkey is not null)
            {
                builder.UseSetting("Valkey:Enabled", "true");
                builder.UseSetting("Valkey:Areas:RateLimiting", "true");
                builder.UseSetting("ConnectionStrings:Valkey", valkey);
                // Más holgado que los 100 ms de producción (mismo criterio que ValkeyAclCompatibilityTests): pasado el tope, el
                // limitador cae a la memoria de cada host y el cupo deja de ser compartido. Con la máquina cargada eso pasaba y la
                // tercera request salía 200 sin que la prueba midiera lo que dice medir.
                builder.UseSetting("Valkey:OperationTimeoutMs", "2000");
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddTransient<IStartupFilter, ProbeStartupFilter>();
                if (windowClock is not null)
                {
                    // El segundo host de la prueba hereda esto: WithWebHostBuilder encadena la configuración.
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(windowClock);
                }
            });
        });
        return new Fixture(factory, connectionString, tenant.TenantId, member);
    }

    private static Task<HttpResponseMessage> PostProbeAsync(HttpClient client, string path = ProbeUrl) =>
        client.PostAsync(path, JsonContent.Create(new { }), Ct);

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    [Fact]
    public async Task AnExternalPostNeedsNoCsrfHeaderWithTheStubOff()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        using var client = CreateExternalClient(f.Factory, null);

        var response = await PostProbeAsync(client);

        // El 401 es el de la clave; sin la exención sería el 403 «Missing required client header».
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("external.auth.invalid_key", (await BodyAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task TheExemptionDidNotWidenToInternalRoutes()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        using var client = f.Factory.CreateClient();

        var response = await client.PostAsync("/api/v1/auth/logout", content: null, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Missing required client header.", (await BodyAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task TheKeyLimitAnswers429WithCodeAndRetryAfter()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, perKey: 2);
        using var _ = f.Factory;
        var (_, plaintext) = await SeedApiKeyAsync(f.ConnectionString, f.TenantId, f.MemberId, SendScope);
        using var client = CreateExternalClient(f.Factory, plaintext);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
        var third = await client.GetAsync(ExternalConnectionsUrl, Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("application/problem+json", third.Content.Headers.ContentType?.MediaType);
        var body = await BodyAsync(third);
        Assert.Equal("external.rate_limited", body.GetProperty("code").GetString());
        Assert.Equal(429, body.GetProperty("status").GetInt32());
        var retryAfter = Assert.Single(third.Headers.GetValues("Retry-After"));
        var seconds = int.Parse(retryAfter, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(seconds, 1, 60);
    }

    [Fact]
    public async Task TheKeyLimitIsPerKey()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, perKey: 2);
        using var _ = f.Factory;
        var (_, first) = await SeedApiKeyAsync(f.ConnectionString, f.TenantId, f.MemberId, SendScope, name: "Primera");
        var (_, second) = await SeedApiKeyAsync(f.ConnectionString, f.TenantId, f.MemberId, SendScope, name: "Segunda");
        using var firstClient = CreateExternalClient(f.Factory, first);
        using var secondClient = CreateExternalClient(f.Factory, second);

        await firstClient.GetAsync(ExternalConnectionsUrl, Ct);
        await firstClient.GetAsync(ExternalConnectionsUrl, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await firstClient.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await secondClient.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
    }

    [Fact]
    public async Task TheIpLimitStopsInventedKeysWith429AndCode()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, perIp: 3);
        using var _ = f.Factory;
        using var client = CreateExternalClient(f.Factory, InventedKey);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
        }

        var fourth = await client.GetAsync(ExternalConnectionsUrl, Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.Equal("application/problem+json", fourth.Content.Headers.ContentType?.MediaType);
        Assert.Equal("external.rate_limited", (await BodyAsync(fourth)).GetProperty("code").GetString());
        Assert.True(fourth.Headers.Contains("Retry-After"));
    }

    // Spec 2026-11-13, D-3: con Valkey:Areas:RateLimiting el cupo de la clave se cuenta en Valkey y no por pod. Dos hosts son
    // dos pods: cada uno con su contenedor de DI y su limitador particionado, y el mismo Valkey.
    [Fact]
    public async Task TheKeyLimitIsSharedAcrossTwoHosts()
    {
        await using var valkey = await ValkeyTestServer.StartAsync(Ct);
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, perKey: 2, valkey: ValkeyTestServer.ConnectionString(valkey));
        using var _ = f.Factory;
        using var second = f.Factory.WithWebHostBuilder(_ => { });
        var (_, plaintext) = await SeedApiKeyAsync(f.ConnectionString, f.TenantId, f.MemberId, SendScope);
        using var clientA = CreateExternalClient(f.Factory, plaintext);
        using var clientB = CreateExternalClient(second, plaintext);
        using var hosts = await WaitUntilBothHostsHaveValkeyAsync(f.Factory, second);

        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
        var third = await clientA.GetAsync(ExternalConnectionsUrl, Ct);

        hosts.AssertNoRateLimitingFallbacks();
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("external.rate_limited", (await BodyAsync(third)).GetProperty("code").GetString());
        AssertRetryAfterWithinTheWindow(third);
    }

    [Fact]
    public async Task TheIpLimitIsSharedAcrossTwoHosts()
    {
        await using var valkey = await ValkeyTestServer.StartAsync(Ct);
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, perIp: 2, valkey: ValkeyTestServer.ConnectionString(valkey));
        using var _ = f.Factory;
        using var second = f.Factory.WithWebHostBuilder(_ => { });
        using var clientA = CreateExternalClient(f.Factory, InventedKey);
        using var clientB = CreateExternalClient(second, InventedKey);
        using var hosts = await WaitUntilBothHostsHaveValkeyAsync(f.Factory, second);

        Assert.Equal(HttpStatusCode.Unauthorized, (await clientA.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await clientB.GetAsync(ExternalConnectionsUrl, Ct)).StatusCode);
        var third = await clientA.GetAsync(ExternalConnectionsUrl, Ct);

        hosts.AssertNoRateLimitingFallbacks();
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("external.rate_limited", (await BodyAsync(third)).GetProperty("code").GetString());
        AssertRetryAfterWithinTheWindow(third);
    }

    private static void AssertRetryAfterWithinTheWindow(HttpResponseMessage response)
    {
        var retryAfter = Assert.Single(response.Headers.GetValues("Retry-After"));
        Assert.InRange(int.Parse(retryAfter, System.Globalization.CultureInfo.InvariantCulture), 1, 60);
    }

    // Los dos hosts de la prueba, vistos por sus métricas: se arranca el host (Services), se espera por estado a que conecte con Valkey
    // y, al final, se afirma que ningún limitador cayó a su memoria. Sin la espera, una request que llega antes de la conexión cuenta en
    // la memoria de su host y el cupo deja de ser compartido (StartupConnectTimeout de ValkeyConnection es de 2 s; con la máquina
    // cargada el connect pasa de ahí y el host arranca igual).
    private static readonly TimeSpan ValkeyConnectTimeout = TimeSpan.FromSeconds(60);

    private sealed class TwoValkeyHosts(ValkeyConnectionRecorder first, ValkeyConnectionRecorder second) : IDisposable
    {
        public void AssertNoRateLimitingFallbacks()
        {
            first.AssertNoRateLimitingFallbacks();
            second.AssertNoRateLimitingFallbacks();
        }

        public void Dispose()
        {
            first.Dispose();
            second.Dispose();
        }
    }

    private static async Task<TwoValkeyHosts> WaitUntilBothHostsHaveValkeyAsync(
        WebApplicationFactory<Program> first, WebApplicationFactory<Program> second)
    {
        var a = new ValkeyConnectionRecorder("A", first.Services.GetRequiredService<IMeterFactory>());
        var b = new ValkeyConnectionRecorder("B", second.Services.GetRequiredService<IMeterFactory>());
        var hosts = new TwoValkeyHosts(a, b);
        try
        {
            await a.WaitUntilConnectedAsync(ValkeyConnectTimeout, Ct);
            await b.WaitUntilConnectedAsync(ValkeyConnectTimeout, Ct);
            return hosts;
        }
        catch
        {
            hosts.Dispose();
            throw;
        }
    }

    // El limitador de Valkey corta la ventana en cada minuto de la época Unix (V6), con TimeProvider.GetUtcNow(). Con el reloj real,
    // tres requests a ambos lados del corte caerían en dos ventanas y la tercera pasaría. La prueba fija ese reloj en el inicio de un
    // minuto.
    //
    // Alcance: SharedRateLimitPartitions (interno de Bootstrapper) recibe el TimeProvider del singleton de DI, así que no se puede
    // acotar al limitador sin abrir internos: el reloj cambia para todo el host. Revisado en src/ quién lo consume (2026-12-20):
    //  - GetUtcNow(): cachés de permisos, sesiones y parámetros legales (TTL), presencia, LocalRealtimePresence, throttle de login del
    //    comprador, SiigoTokenCache e InvoiceBatchWorker. Con un instante fijo una entrada nunca vence y un vencimiento futuro se ve
    //    algo más lejano; la prueba dura segundos y no tiene datos de esos módulos, y de esas áreas sólo la de limitadores está
    //    prendida (Valkey:Areas:RateLimiting), así que el resto usa su respaldo de memoria sin TTL observable.
    //  - GetTimestamp()/GetElapsedTime() (CampaignDispatchWorker, ScheduledMessageWorker, InvoiceBatchWorker) y CreateTimer()
    //    (WmsWarehouseNoticeCoalescer usa TimeProvider.System por su constructor, no el de DI): congelados, un bucle «hasta gastar un
    //    intervalo» no terminaría. No hay que delegarlos: la clase base TimeProvider ya los resuelve con Stopwatch y un Timer reales
    //    (comprobado: una subclase que sólo fija GetUtcNow() mide 208 ms tras un Delay de 200 ms y dispara su timer), igual que
    //    TimeProvider.System. Por eso la clase fija sólo GetUtcNow().
    // Una sola instancia para los dos hosts (ArrangeAsync): ConfigureTestServices corre por cada host que se construye, y calcular el
    // minuto ahí daba a cada host su propia ventana si el minuto cambiaba entre un arranque y otro (rojas 200/401 en la tercera request).
    // El cálculo de la ventana sólo lee GetUtcNow().
    private sealed class FixedWindowClock(DateTimeOffset windowStart) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => windowStart;
    }

    private static FixedWindowClock StartOfAMinute()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new FixedWindowClock(DateTimeOffset.FromUnixTimeSeconds(now - (now % 60)));
    }

    [Fact]
    public async Task A401AndA429OnTheExternalApiWriteNoFailureRow()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, perKey: 1, perIp: 4);
        using var _ = f.Factory;
        var (_, plaintext) = await SeedApiKeyAsync(f.ConnectionString, f.TenantId, f.MemberId, SendScope);
        using var keyed = CreateExternalClient(f.Factory, plaintext);
        using var invented = CreateExternalClient(f.Factory, InventedKey);

        Assert.Equal(HttpStatusCode.OK, (await PostProbeAsync(keyed)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostProbeAsync(keyed)).StatusCode); // límite de la clave
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostProbeAsync(invented)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostProbeAsync(invented)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostProbeAsync(invented)).StatusCode); // límite por IP

        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM platform.request_failures"));
    }

    [Fact]
    public async Task A403OnTheExternalApiWritesAFailureRow()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var (_, plaintext) = await SeedApiKeyAsync(f.ConnectionString, f.TenantId, f.MemberId, SendScope);
        using var client = CreateExternalClient(f.Factory, plaintext);

        var response = await PostProbeAsync(client, ProbeUrl + "/forbidden");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(
            1L,
            await CountAsync(
                f.ConnectionString,
                "SELECT count(*) FROM platform.request_failures WHERE status_code = 403 AND path = @path",
                ("path", ProbeUrl + "/forbidden")));
    }

    [Theory]
    [InlineData("/unauthorized", HttpStatusCode.Unauthorized, "Autenticación requerida", "probe.unauthorized")]
    [InlineData("/forbidden", HttpStatusCode.Forbidden, "Acceso denegado", ExternalApiErrorCodes.ScopeMissing)]
    public async Task TheCentralHandlerTitlesA401AndA403InSpanish(string path, HttpStatusCode status, string title, string code)
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var (_, plaintext) = await SeedApiKeyAsync(f.ConnectionString, f.TenantId, f.MemberId, SendScope);
        using var client = CreateExternalClient(f.Factory, plaintext);

        var response = await PostProbeAsync(client, ProbeUrl + path);

        Assert.Equal(status, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal(title, body.GetProperty("title").GetString());
        Assert.Equal(code, body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AnInternalRouteAnswersTheSameValidationText()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        using var client = f.Factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Qep-Client", "web");

        var response = await PostProbeAsync(client, InternalInvalidUrl);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("Datos no válidos", body.GetProperty("title").GetString());
        Assert.Equal("Algunos datos no son válidos. Revisa cada campo e intenta de nuevo.", body.GetProperty("detail").GetString());
        Assert.Equal("""{"name":["Escribe un nombre."]}""", body.GetProperty("errors").GetRawText());
    }

    [Fact]
    public async Task TheFailureLogKeepsTheRawValidationText()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication) y sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        using var client = f.Factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Qep-Client", "web");

        await PostProbeAsync(client, InternalInvalidUrl);

        Assert.Equal(
            1L,
            await CountAsync(
                f.ConnectionString,
                "SELECT count(*) FROM platform.request_failures WHERE path = @path AND detail LIKE '%name: Escribe un nombre.%'",
                ("path", InternalInvalidUrl)));
    }

    /// <summary>Monta, sobre el grupo real de la API externa, un <c>POST</c> que responde 200 y otros que lanzan un 401 y un 403 por el
    /// manejador central. Fuera del grupo, una ruta interna que lanza un 422 de validación.</summary>
    private sealed class ProbeStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            var routes = Assert.IsAssignableFrom<IEndpointRouteBuilder>(app.Properties["__EndpointRouteBuilder"]);
            var group = ExternalApiEndpoints.MapExternalGroup(routes);
            group.MapPost("/probe", () => Results.Ok());
            group.MapPost("/probe/forbidden", Forbidden);
            group.MapPost("/probe/unauthorized", Unauthorized);
            routes.MapPost(InternalInvalidUrl, Invalid).AllowAnonymous();
        };

        private static IResult Forbidden() =>
            throw new RequestForbiddenException(ExternalApiErrorCodes.ScopeMissing, "Sonda.");

        private static IResult Unauthorized() =>
            throw new RequestUnauthorizedException("probe.unauthorized", "Sonda.");

        private static IResult Invalid() =>
            throw new ValidationException([new ValidationFailure("name", "Escribe un nombre.")]);
    }
}
