using Bootstrapper.Valkey;
using Bootstrapper.Valkey.RateLimiting;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Buyers.Application;
using StackExchange.Redis;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// Los contadores de intentos del login del comprador contra un Valkey real con la ACL de producción: el del par correo + IP y el
/// tope del correo, lo que comparten los pods, de dónde sale el <c>Retry-After</c>, el respaldo en memoria si Valkey falla y los
/// borrados.
/// </summary>
public sealed class ValkeyBuyerLoginThrottleTests(ValkeyAclServer server) : IClassFixture<ValkeyAclServer>
{
    // Cada prueba usa su propio correo: el servidor es uno para toda la clase.
    private static string NewEmail() => $"{Guid.NewGuid():N}@correo.com";

    private const string Ip = "203.0.113.10";
    private const string OtherIp = "203.0.113.20";

    private string ConnectionString() => ValkeyTestServer.ConnectionString(server.Container, asQep: true);

    // Cada intento desde una IP nueva: sólo gasta el tope del correo. Afirma que todos pasan.
    private static async Task SpreadAsync(ValkeyBuyerLoginThrottle throttle, string email, int attempts, int firstVisitor = 1)
    {
        for (var visitor = firstVisitor; visitor < firstVisitor + attempts; visitor++)
        {
            Assert.Null(await throttle.TryReserveAttemptAsync(email, $"198.51.100.{visitor}", Ct));
        }
    }

    // Dos pods: cada uno con su propia conexión y su propio adaptador. El contador vive en Valkey, no en el pod.
    [Fact]
    public async Task TwoInstancesShareTheVisitorCounter()
    {
        await using var podA = await Harness.StartAsync(ConnectionString(), server.Container);
        await using var podB = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            Assert.Null(await podA.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Null(await podB.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        }

        // Cinco intentos entre los dos pods: el sexto, en cualquiera, ya está bloqueado.
        Assert.NotNull(await podA.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        Assert.NotNull(await podB.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        Assert.Equal(0, podA.Fallbacks.Count("rate_limiting"));
        Assert.Equal(0, podB.Fallbacks.Count("rate_limiting"));
    }

    [Fact]
    public async Task TheRetryAfterComesFromTheTtlOfTheKey()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        }

        var retryAfter = await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        var ttl = await pod.Database.KeyTimeToLiveAsync(ValkeyBuyerLoginThrottle.VisitorKey(email, Ip));
        Assert.NotNull(ttl);
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter.Value, TimeSpan.FromMinutes(14), BuyerLoginLockout.Window + ValkeyTestServer.ClockSkew);
        // Es el TTL de la clave (con unos instantes de diferencia entre las dos lecturas), no la ventana entera.
        Assert.InRange((retryAfter.Value - ttl.Value).Duration(), TimeSpan.Zero, ValkeyTestServer.ClockSkew);
    }

    // El TTL no se renueva con cada intento: la ventana empieza en el primero.
    [Fact]
    public async Task TheWindowStartsAtTheFirstAttemptAndIsNotRenewed()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();
        var keys = new[] { ValkeyBuyerLoginThrottle.VisitorKey(email, Ip), ValkeyBuyerLoginThrottle.EmailKey(email) };
        await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        foreach (var key in keys)
        {
            await pod.Database.KeyExpireAsync(key, TimeSpan.FromMinutes(3));
        }

        await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        foreach (var key in keys)
        {
            var ttl = await pod.Database.KeyTimeToLiveAsync(key);
            Assert.NotNull(ttl);
            Assert.InRange(ttl.Value, TimeSpan.Zero, TimeSpan.FromMinutes(3) + ValkeyTestServer.ClockSkew);
        }
    }

    [Fact]
    public async Task AnotherVisitorIsNotLocked()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        }

        Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, OtherIp, Ct));
        Assert.Equal(0, pod.Fallbacks.Count("rate_limiting"));
    }

    [Fact]
    public async Task TheEmailCapIsSharedAcrossVisitorsAndPods()
    {
        await using var podA = await Harness.StartAsync(ConnectionString(), server.Container);
        await using var podB = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();

        await SpreadAsync(podA.Throttle, email, 25);
        await SpreadAsync(podB.Throttle, email, 25, firstVisitor: 26);

        Assert.NotNull(await podA.Throttle.TryReserveAttemptAsync(email, "198.51.100.200", Ct));
        Assert.NotNull(await podB.Throttle.TryReserveAttemptAsync(email, "198.51.100.201", Ct));
        Assert.Equal(0, podA.Fallbacks.Count("rate_limiting"));
        Assert.Equal(0, podB.Fallbacks.Count("rate_limiting"));
    }

    [Fact]
    public async Task RejectedVisitorAttemptsDoNotCountTowardsTheEmailCap()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();

        for (var attempt = 0; attempt < 12; attempt++)
        {
            await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        }

        // Sólo los cinco que el par dejó pasar llegaron al contador del correo.
        Assert.Equal(5, (int)await pod.Database.StringGetAsync(ValkeyBuyerLoginThrottle.EmailKey(email)));
    }

    [Fact]
    public async Task TheRetryAfterOfTheEmailCapComesFromItsKeyTtl()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();
        await SpreadAsync(pod.Throttle, email, 50);

        var retryAfter = await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        var ttl = await pod.Database.KeyTimeToLiveAsync(ValkeyBuyerLoginThrottle.EmailKey(email));
        Assert.NotNull(ttl);
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter.Value, TimeSpan.FromMinutes(59), BuyerLoginLockout.EmailWindow + ValkeyTestServer.ClockSkew);
        Assert.InRange((retryAfter.Value - ttl.Value).Duration(), TimeSpan.Zero, ValkeyTestServer.ClockSkew);
    }

    [Fact]
    public async Task TheKeysNeverHoldTheEmailOrTheIpInTheClear()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();

        await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        var visitorKey = (string)ValkeyBuyerLoginThrottle.VisitorKey(email, Ip)!;
        var emailKey = (string)ValkeyBuyerLoginThrottle.EmailKey(email)!;
        Assert.StartsWith("qep:buyer:loginattempts:ip:", visitorKey);
        Assert.StartsWith("qep:buyer:loginattempts:email:", emailKey);
        foreach (var key in new[] { visitorKey, emailKey })
        {
            Assert.DoesNotContain(email, key, StringComparison.Ordinal);
            Assert.DoesNotContain(Ip, key, StringComparison.Ordinal);
            Assert.True(await pod.Database.KeyExistsAsync(key));
        }
    }

    [Fact]
    public async Task ClearVisitorDeletesOnlyThePairKey()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        }

        await pod.Throttle.ClearVisitorAsync(email, Ip, Ct);

        Assert.False(await pod.Database.KeyExistsAsync(ValkeyBuyerLoginThrottle.VisitorKey(email, Ip)));
        Assert.True(await pod.Database.KeyExistsAsync(ValkeyBuyerLoginThrottle.EmailKey(email)));
        Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        Assert.Equal(0, pod.Fallbacks.Count("rate_limiting"));
    }

    [Fact]
    public async Task ClearAfterResetDeletesBothKeys()
    {
        await using var pod = await Harness.StartAsync(ConnectionString(), server.Container);
        var email = NewEmail();
        await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        await pod.Throttle.ClearAfterResetAsync(email, Ip, Ct);

        Assert.False(await pod.Database.KeyExistsAsync(ValkeyBuyerLoginThrottle.VisitorKey(email, Ip)));
        Assert.False(await pod.Database.KeyExistsAsync(ValkeyBuyerLoginThrottle.EmailKey(email)));
        Assert.Equal(0, pod.Fallbacks.Count("rate_limiting"));
    }

    // Contenedor propio: detenerlo dejaría sin Valkey al resto de las pruebas de la clase.
    [Fact]
    public async Task WithValkeyDownTheMemoryFallbackCountsAndLocks()
    {
        await using var container = await ValkeyTestServer.StartAsync(withProductionAcl: true, Ct);
        await using var pod = await Harness.StartAsync(ValkeyTestServer.ConnectionString(container, asQep: true), container);
        var email = NewEmail();
        await container.StopAsync(Ct);
        var before = pod.Fallbacks.Count("rate_limiting");

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        }

        var retryAfter = await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter.Value, TimeSpan.FromMinutes(14), BuyerLoginLockout.Window);
        Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, OtherIp, Ct));
        Assert.Equal(before + 7, pod.Fallbacks.Count("rate_limiting"));
    }

    [Fact]
    public async Task ClearAlsoForgetsTheAttemptsCountedInTheMemoryFallback()
    {
        await using var container = await ValkeyTestServer.StartAsync(withProductionAcl: true, Ct);
        await using var pod = await Harness.StartAsync(ValkeyTestServer.ConnectionString(container, asQep: true), container);
        var email = NewEmail();
        await container.StopAsync(Ct);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        }

        await pod.Throttle.ClearVisitorAsync(email, Ip, Ct);

        Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct));

        // El restablecimiento también olvida el tope del correo contado en memoria.
        await SpreadAsync(pod.Throttle, email, 44);
        await pod.Throttle.ClearAfterResetAsync(email, Ip, Ct);
        await SpreadAsync(pod.Throttle, email, 50, firstVisitor: 100);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly ValkeyConnection _connection;

        private Harness(
            ServiceProvider provider,
            ValkeyConnection connection,
            ValkeyBuyerLoginThrottle throttle,
            ValkeySessionCacheTests.FallbackCounter fallbacks)
        {
            _provider = provider;
            _connection = connection;
            Throttle = throttle;
            Fallbacks = fallbacks;
        }

        public ValkeyBuyerLoginThrottle Throttle { get; }

        public ValkeySessionCacheTests.FallbackCounter Fallbacks { get; }

        public IDatabase Database => _connection.Multiplexer!.GetDatabase();

        public static async Task<Harness> StartAsync(string connectionString, IContainer container)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Valkey"] = connectionString })
                .Build();
            var provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
            var factory = provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>();
            var options = Options.Create(new ValkeyOptions
            {
                Enabled = true,
                OperationTimeoutMs = ValkeyTestServer.OperationTimeoutMs,
                Areas = { RateLimiting = true },
            });
            var connection = new ValkeyConnection(configuration, options, NullLogger<ValkeyConnection>.Instance);
            var fallbacks = new ValkeySessionCacheTests.FallbackCounter(factory);
            var gateway = new ValkeyGateway(
                connection, options, new ValkeyMetrics(factory, connection), NullLogger<ValkeyGateway>.Instance);
            await connection.StartAsync(Ct);
            await ValkeyTestServer.WaitConnectedAsync(connection, container, Ct);
            return new Harness(provider, connection, new ValkeyBuyerLoginThrottle(gateway, TimeProvider.System), fallbacks);
        }

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
            Fallbacks.Dispose();
            await _provider.DisposeAsync();
        }
    }
}
