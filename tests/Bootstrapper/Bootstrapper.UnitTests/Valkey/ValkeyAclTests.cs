using Bootstrapper.Valkey;
using DotNet.Testcontainers.Containers;
using StackExchange.Redis;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>Un Valkey con la ACL de producción, uno para toda la clase.</summary>
public sealed class ValkeyAclServer : IAsyncLifetime
{
    internal IContainer Container { get; private set; } = null!;

    public async ValueTask InitializeAsync() =>
        Container = await ValkeyTestServer.StartAsync(withProductionAcl: true, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => Container.DisposeAsync();
}

/// <summary>
/// Review Focus 1 del plan de Valkey: con <c>user default off</c> y <c>-@dangerous</c>, el <c>INFO</c>/<c>CONFIG</c> del
/// handshake, el canal <c>__Booksleeve_MasterChanged</c> o la clave de desempate pueden dejar el multiplexer
/// desconectado o lanzando <c>NOPERM</c>. Estas pruebas conectan con las mismas opciones que usa el backend.
/// </summary>
public sealed class ValkeyAclTests(ValkeyAclServer server) : IClassFixture<ValkeyAclServer>
{
    [Fact]
    public async Task TheMultiplexerWorksUnderTheProductionAcl()
    {
        await using var mux = await ConnectionMultiplexer.ConnectAsync(
            ValkeyConnection.BuildOptions(ValkeyTestServer.ConnectionString(server.Container, asQep: true)));
        Assert.True(mux.IsConnected);
        var db = mux.GetDatabase();

        Assert.Equal(1, await db.StringIncrementAsync("qep:probe"));
        Assert.True(await db.KeyExpireAsync("qep:probe", TimeSpan.FromSeconds(61), ExpireWhen.HasNoExpiry));
        Assert.False(await db.KeyExpireAsync("qep:probe", TimeSpan.FromSeconds(61), ExpireWhen.HasNoExpiry));

        // La primitiva del limitador (V1): INCR + EXPIRE NX en un MULTI, sin Lua.
        var transaction = db.CreateTransaction();
        _ = transaction.StringIncrementAsync("qep:rl:probe");
        _ = transaction.KeyExpireAsync("qep:rl:probe", TimeSpan.FromSeconds(61), ExpireWhen.HasNoExpiry);
        Assert.True(await transaction.ExecuteAsync());

        Assert.True(await db.SortedSetAddAsync("qep:presence:probe", "m", 1));

        await mux.GetSubscriber().PublishAsync(RedisChannel.Literal("qep:wake:probe"), "");
    }

    // Los contadores de intentos del login del comprador: INCR + EXPIRE NX + PTTL en un MULTI para reservar el intento y DEL para
    // borrarlos, sobre qep:buyer:loginattempts:ip:* y :email:*, sin Lua.
    [Fact]
    public async Task TheBuyerLoginThrottlePrimitivesPassTheProductionAcl()
    {
        await using var mux = await ConnectionMultiplexer.ConnectAsync(
            ValkeyConnection.BuildOptions(ValkeyTestServer.ConnectionString(server.Container, asQep: true)));
        var db = mux.GetDatabase();
        var keys = new[]
        {
            ValkeyKeys.BuyerLoginAttemptsByVisitor("0123456789abcdef"),
            ValkeyKeys.BuyerLoginAttemptsByEmail("0123456789abcdef"),
        };

        foreach (var key in keys)
        {
            var transaction = db.CreateTransaction();
            var counter = transaction.StringIncrementAsync(key);
            _ = transaction.KeyExpireAsync(key, TimeSpan.FromMinutes(15), ExpireWhen.HasNoExpiry);
            var ttl = transaction.KeyTimeToLiveAsync(key);
            Assert.True(await transaction.ExecuteAsync());
            Assert.Equal(1L, await counter);
            Assert.NotNull(await ttl);
            Assert.InRange((await ttl)!.Value, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
        }

        // DEL de las dos a la vez, como el restablecimiento.
        Assert.Equal(2L, await db.KeyDeleteAsync(keys));
    }

    // Spec 2026-12-07 §2.3: the commands of the active presence key (qep:rt:active:...), ZCOUNT the only new one for the repo.
    [Fact]
    public async Task TheActivePresencePrimitivesPassTheProductionAcl()
    {
        await using var mux = await ConnectionMultiplexer.ConnectAsync(
            ValkeyConnection.BuildOptions(ValkeyTestServer.ConnectionString(server.Container, asQep: true)));
        var db = mux.GetDatabase();
        RedisKey key = "qep:rt:active:probe";

        Assert.True(await db.SortedSetAddAsync(key, "conn-1", 100));
        Assert.True(await db.SortedSetAddAsync(key, "conn-2", 200));
        Assert.True(await db.KeyExpireAsync(key, TimeSpan.FromSeconds(120)));
        Assert.Equal(1L, await db.SortedSetLengthAsync(key, 100, double.PositiveInfinity, Exclude.Start));
        Assert.Equal(1L, await db.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, 150, Exclude.Stop));
        Assert.True(await db.SortedSetRemoveAsync(key, "conn-2"));
    }

    // ValkeyACLDenied (2026-11-17) disparaba todo el tiempo: el cliente mandaba INFO y CONFIG al conectar y en cada chequeo
    // de configuración (ConfigCheckSeconds, 60 s), y -@dangerous los rechaza. El ruido tapa la señal de seguridad: con las
    // opciones del backend y la ACL de producción (con +info), conectar, usar y reconfigurar no deja nada en ACL LOG.
    // Sin +info la prueba vuelve a fallar, con un SET sobre una clave binaria: es la sonda de réplica del cliente.
    [Fact]
    public async Task TheClientSendsNothingTheAclDenies()
    {
        await using var auditor = await ConnectionMultiplexer.ConnectAsync(
            ValkeyTestServer.AuditorConnectionString(server.Container));
        var auditorDb = auditor.GetDatabase();
        await auditorDb.ExecuteAsync("ACL", "LOG", "RESET");

        await using (var mux = await ConnectionMultiplexer.ConnectAsync(
            ValkeyConnection.BuildOptions(ValkeyTestServer.ConnectionString(server.Container, asQep: true))))
        {
            var db = mux.GetDatabase();
            await db.StringIncrementAsync("qep:noise:probe");
            await db.KeyExpireAsync("qep:noise:probe", TimeSpan.FromSeconds(61), ExpireWhen.HasNoExpiry);
            await mux.GetSubscriber().PublishAsync(RedisChannel.Literal("qep:wake:noise"), "");

            // Lo mismo que hace el chequeo periódico de configuración.
            Assert.True(await mux.ConfigureAsync());
            Assert.True(mux.IsConnected);
        }

        var entries = (RedisResult[])(await auditorDb.ExecuteAsync("ACL", "LOG"))!;
        var denied = entries
            .Select(entry => entry.ToDictionary())
            .Select(entry => $"{entry["username"]}:{entry["reason"]}:{entry["object"]} [{entry["client-info"]}]")
            .ToList();
        Assert.True(denied.Count == 0, "ACL LOG: " + string.Join(", ", denied));
    }

    // Prueba que la anterior no pasa por vacía: la ACL de verdad está cargada.
    [Fact]
    public async Task TheAclIsReallyLoaded()
    {
        await using var mux = await ConnectionMultiplexer.ConnectAsync(
            ValkeyConnection.BuildOptions(ValkeyTestServer.ConnectionString(server.Container, asQep: true)));
        var db = mux.GetDatabase();

        var outsideThePrefix = await Assert.ThrowsAsync<RedisServerException>(() => db.StringSetAsync("other:x", "1"));
        Assert.Contains("NOPERM", outsideThePrefix.Message, StringComparison.Ordinal);

        var script = await Assert.ThrowsAsync<RedisServerException>(() => db.ScriptEvaluateAsync("return 1"));
        Assert.Contains("NOPERM", script.Message, StringComparison.Ordinal);
    }
}
