using Modules.Buyers.Application;
using StackExchange.Redis;

namespace Bootstrapper.Valkey.RateLimiting;

/// <summary>
/// El contador de intentos del login del comprador compartido por todos los pods, con <c>Valkey:Areas:RateLimiting</c> prendida. La
/// clave es <c>qep:buyer:loginattempts:{ShortHash(correo)}</c>, nunca el correo en claro. Reservar un intento es un solo
/// <c>MULTI</c> + <c>INCR</c> + <c>EXPIRE clave ventana NX</c> + <c>PTTL</c> + <c>EXEC</c> (la ventana empieza en el primero y no
/// se renueva; atómico entre pods y sin Lua, que la ACL de producción quita), y <c>DEL</c> borra el contador. Nunca falla abierto
/// ni lanza: si Valkey no responde, usa un <see cref="MemoryBuyerLoginThrottle"/> del pod (el límite de antes, por pod, mientras
/// dure la caída); el gateway cuenta cada respaldo en <c>qep.valkey.fallbacks{area="rate_limiting"}</c>.
/// </summary>
internal sealed class ValkeyBuyerLoginThrottle(ValkeyGateway gateway, TimeProvider time) : IBuyerLoginThrottle
{
    private readonly MemoryBuyerLoginThrottle _fallback = new(time);

    public Task ClearVisitorAsync(string emailKey, string visitorKey, CancellationToken cancellationToken) =>
        ClearAsync(emailKey, cancellationToken);

    public Task ClearAfterResetAsync(string emailKey, string visitorKey, CancellationToken cancellationToken) =>
        ClearAsync(emailKey, cancellationToken);

    public async Task<TimeSpan?> TryReserveAttemptAsync(string emailKey, string visitorKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(emailKey);
        var attempt = await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            async database =>
            {
                var transaction = database.CreateTransaction();
                var counter = transaction.StringIncrementAsync(key);
                var expire = transaction.KeyExpireAsync(key, BuyerLoginLockout.Window, ExpireWhen.HasNoExpiry);
                var ttl = transaction.KeyTimeToLiveAsync(key);
                var execute = transaction.ExecuteAsync();
                await Task.WhenAll(execute, counter, expire, ttl).ConfigureAwait(false);
                var attempts = await counter.ConfigureAwait(false);
                if (attempts <= BuyerLoginLockout.MaxFailures)
                {
                    return (TimeSpan?)null;
                }

                // Sin TTL (la clave quedó sin ventana) se bloquea por una ventana entera: nunca falla abierto.
                var remaining = await ttl.ConfigureAwait(false);
                return remaining is { } left && left > TimeSpan.Zero ? left : BuyerLoginLockout.Window;
            },
            cancellationToken).ConfigureAwait(false);

        return attempt.Succeeded ? attempt.Value : _fallback.TryReserve(emailKey);
    }

    private async Task ClearAsync(string emailKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(emailKey);
        // También el respaldo: un intento contado en memoria durante una caída no debe sobrevivir a una contraseña correcta.
        _fallback.Clear(emailKey);
        await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            database => database.KeyDeleteAsync(key),
            cancellationToken).ConfigureAwait(false);
    }

    internal static RedisKey KeyOf(string emailKey) => ValkeyKeys.BuyerLoginAttempts(ValkeyKeys.ShortHash(emailKey));
}
