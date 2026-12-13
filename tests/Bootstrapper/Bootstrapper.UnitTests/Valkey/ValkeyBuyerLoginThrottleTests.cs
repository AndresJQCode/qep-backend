using Bootstrapper.Valkey;
using Bootstrapper.Valkey.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Buyers.Application;
using StackExchange.Redis;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// El contador de intentos del login del comprador contra un Valkey real con la ACL de producción: lo que comparten los pods, de
/// dónde sale el <c>Retry-After</c>, el respaldo en memoria si Valkey falla y el borrado.
/// </summary>
public sealed class ValkeyBuyerLoginThrottleTests(ValkeyAclServer server) : IClassFixture<ValkeyAclServer>
{
    // Cada prueba usa su propio correo: el servidor es uno para toda la clase.
    private static string NewEmail() => $"{Guid.NewGuid():N}@correo.com";

    private const string Ip = "203.0.113.10";

    private string ConnectionString() => ValkeyTestServer.ConnectionString(server.Container, asQep: true);

    // Dos pods: cada uno con su propia conexión y su propio adaptador. El contador vive en Valkey, no en el pod.
    [Fact]
    public async Task TwoInstancesShareTheCounter()
    {
        await using var podA = await Harness.StartAsync(ConnectionString());
        await using var podB = await Harness.StartAsync(ConnectionString());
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
        await using var pod = await Harness.StartAsync(ConnectionString());
        var email = NewEmail();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
        }

        var retryAfter = await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        var ttl = await pod.Database.KeyTimeToLiveAsync(ValkeyBuyerLoginThrottle.KeyOf(email));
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
        await using var pod = await Harness.StartAsync(ConnectionString());
        var email = NewEmail();
        var key = ValkeyBuyerLoginThrottle.KeyOf(email);
        await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        await pod.Database.KeyExpireAsync(key, TimeSpan.FromMinutes(3));

        await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        var ttl = await pod.Database.KeyTimeToLiveAsync(key);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.Zero, TimeSpan.FromMinutes(3) + ValkeyTestServer.ClockSkew);
    }

    [Fact]
    public async Task TheKeyNeverHoldsTheEmailInTheClear()
    {
        await using var pod = await Harness.StartAsync(ConnectionString());
        var email = NewEmail();

        await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);

        var key = (string)ValkeyBuyerLoginThrottle.KeyOf(email)!;
        Assert.StartsWith("qep:buyer:loginattempts:", key);
        Assert.DoesNotContain(email, key, StringComparison.Ordinal);
        Assert.True(await pod.Database.KeyExistsAsync(key));
    }

    [Fact]
    public async Task ClearDeletesTheCounterInValkey()
    {
        await using var pod = await Harness.StartAsync(ConnectionString());
        var email = NewEmail();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        }

        await pod.Throttle.ClearVisitorAsync(email, Ip, Ct);

        Assert.False(await pod.Database.KeyExistsAsync(ValkeyBuyerLoginThrottle.KeyOf(email)));
        Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
    }

    // Contenedor propio: detenerlo dejaría sin Valkey al resto de las pruebas de la clase.
    [Fact]
    public async Task WithValkeyDownTheMemoryFallbackCountsAndLocks()
    {
        await using var container = await ValkeyTestServer.StartAsync(withProductionAcl: true, Ct);
        await using var pod = await Harness.StartAsync(ValkeyTestServer.ConnectionString(container, asQep: true));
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
        Assert.Equal(before + 6, pod.Fallbacks.Count("rate_limiting"));
    }

    [Fact]
    public async Task ClearAlsoForgetsTheAttemptsCountedInTheMemoryFallback()
    {
        await using var container = await ValkeyTestServer.StartAsync(withProductionAcl: true, Ct);
        await using var pod = await Harness.StartAsync(ValkeyTestServer.ConnectionString(container, asQep: true));
        var email = NewEmail();
        await container.StopAsync(Ct);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct);
        }

        await pod.Throttle.ClearVisitorAsync(email, Ip, Ct);

        Assert.Null(await pod.Throttle.TryReserveAttemptAsync(email, Ip, Ct));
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

        public static async Task<Harness> StartAsync(string connectionString)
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
            await ValkeyTestServer.WaitConnectedAsync(connection, Ct);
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
