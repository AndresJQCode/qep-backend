using Modules.Buyers.Application;
using StackExchange.Redis;

namespace Bootstrapper.Valkey.RateLimiting;

/// <summary>
/// El contador de fallos del login del comprador compartido por todos los pods, con <c>Valkey:Areas:RateLimiting</c> prendida. La
/// clave es <c>qep:buyer:loginfail:{ShortHash(correo)}</c>, nunca el correo en claro. Cada fallo es <c>MULTI</c> + <c>INCR</c> +
/// <c>EXPIRE clave ventana NX</c> + <c>EXEC</c> (la ventana empieza en el primero y no se renueva; sin Lua, que la ACL de
/// producción quita); el bloqueo se lee con <c>GET</c> + <c>PTTL</c> y el contador se borra con <c>DEL</c>. Nunca falla abierto ni
/// lanza: si Valkey no responde, usa un <see cref="MemoryBuyerLoginThrottle"/> del pod (el límite de antes, por pod, mientras dure
/// la caída); el gateway cuenta cada respaldo en <c>qep.valkey.fallbacks{area="rate_limiting"}</c>.
/// </summary>
internal sealed class ValkeyBuyerLoginThrottle(ValkeyGateway gateway, TimeProvider time) : IBuyerLoginThrottle
{
    private readonly MemoryBuyerLoginThrottle _fallback = new(time);

    public async Task<TimeSpan?> GetLockRemainingAsync(string emailKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(emailKey);
        var attempt = await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            async database =>
            {
                var count = database.StringGetAsync(key);
                var ttl = database.KeyTimeToLiveAsync(key);
                await Task.WhenAll(count, ttl).ConfigureAwait(false);
                var failures = (await count.ConfigureAwait(false)).TryParse(out long value) ? value : 0;
                return failures >= BuyerLoginLockout.MaxFailures ? await ttl.ConfigureAwait(false) : null;
            },
            cancellationToken).ConfigureAwait(false);

        return attempt.Succeeded ? attempt.Value : _fallback.LockRemaining(emailKey);
    }

    public async Task RecordFailureAsync(string emailKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(emailKey);
        var attempt = await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            async database =>
            {
                var transaction = database.CreateTransaction();
                var counter = transaction.StringIncrementAsync(key);
                var expire = transaction.KeyExpireAsync(key, BuyerLoginLockout.Window, ExpireWhen.HasNoExpiry);
                var execute = transaction.ExecuteAsync();
                await Task.WhenAll(execute, counter, expire).ConfigureAwait(false);
                return await counter.ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        if (!attempt.Succeeded)
        {
            _fallback.RecordFailure(emailKey);
        }
    }

    public async Task ClearAsync(string emailKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(emailKey);
        // También el respaldo: un fallo contado en memoria durante una caída no debe sobrevivir a una contraseña correcta.
        _fallback.Clear(emailKey);
        await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            database => database.KeyDeleteAsync(key),
            cancellationToken).ConfigureAwait(false);
    }

    internal static RedisKey KeyOf(string emailKey) => ValkeyKeys.BuyerLoginFailures(ValkeyKeys.ShortHash(emailKey));
}
