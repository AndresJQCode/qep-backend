using Modules.Buyers.Application;
using StackExchange.Redis;

namespace Bootstrapper.Valkey.RateLimiting;

/// <summary>
/// Los contadores de intentos del login del comprador compartidos por todos los pods, con <c>Valkey:Areas:RateLimiting</c> prendida.
/// El del par correo + IP es <c>qep:buyer:loginattempts:ip:{ShortHash(correo|ip)}</c> y el tope del correo
/// <c>qep:buyer:loginattempts:email:{ShortHash(correo)}</c>, nunca el correo ni la IP en claro. Contar un intento es, por contador, un
/// solo <c>MULTI</c> + <c>INCR</c> + <c>EXPIRE clave ventana NX</c> + <c>PTTL</c> + <c>EXEC</c> (la ventana empieza en el primero y
/// no se renueva; atómico entre pods y sin Lua, que la ACL de producción quita): primero el par y, sólo si el par pasa, el correo.
/// <c>DEL</c> borra el par, o las dos claves al restablecer. Nunca falla abierto ni lanza: si Valkey no responde, usa un
/// <see cref="MemoryBuyerLoginThrottle"/> del pod (los mismos topes, por pod, mientras dure la caída); el gateway cuenta cada respaldo
/// en <c>qep.valkey.fallbacks{area="rate_limiting"}</c>.
/// </summary>
internal sealed class ValkeyBuyerLoginThrottle(ValkeyGateway gateway, TimeProvider time) : IBuyerLoginThrottle
{
    private readonly MemoryBuyerLoginThrottle _fallback = new(time);

    public async Task<TimeSpan?> TryReserveAttemptAsync(string emailKey, string visitorKey, CancellationToken cancellationToken)
    {
        var pairKey = VisitorKey(emailKey, visitorKey);
        var emailCapKey = EmailKey(emailKey);
        var attempt = await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            // El correo sólo se cuenta si el par pasa: un intento rechazado por el par no gasta el tope.
            async database =>
                await CountAsync(database, pairKey, BuyerLoginLockout.MaxFailures, BuyerLoginLockout.Window).ConfigureAwait(false)
                ?? await CountAsync(database, emailCapKey, BuyerLoginLockout.EmailMaxAttempts, BuyerLoginLockout.EmailWindow)
                    .ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

        return attempt.Succeeded ? attempt.Value : _fallback.TryReserve(emailKey, visitorKey);
    }

    public async Task ClearVisitorAsync(string emailKey, string visitorKey, CancellationToken cancellationToken)
    {
        var pairKey = VisitorKey(emailKey, visitorKey);
        // También el respaldo: un intento contado en memoria durante una caída no debe sobrevivir a una contraseña correcta.
        _fallback.ClearVisitor(emailKey, visitorKey);
        await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            database => database.KeyDeleteAsync(pairKey),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearAfterResetAsync(string emailKey, string visitorKey, CancellationToken cancellationToken)
    {
        RedisKey[] keys = [VisitorKey(emailKey, visitorKey), EmailKey(emailKey)];
        _fallback.ClearAfterReset(emailKey, visitorKey);
        await gateway.TryAsync(
            ValkeyArea.RateLimiting,
            database => database.KeyDeleteAsync(keys),
            cancellationToken).ConfigureAwait(false);
    }

    internal static RedisKey VisitorKey(string emailKey, string visitorKey) =>
        ValkeyKeys.BuyerLoginAttemptsByVisitor(ValkeyKeys.ShortHash($"{emailKey}|{visitorKey}"));

    internal static RedisKey EmailKey(string emailKey) => ValkeyKeys.BuyerLoginAttemptsByEmail(ValkeyKeys.ShortHash(emailKey));

    // Cuenta un intento en la clave. null si cabe en el tope; si no, lo que falta de la ventana.
    private static async Task<TimeSpan?> CountAsync(IDatabase database, RedisKey key, int limit, TimeSpan window)
    {
        var transaction = database.CreateTransaction();
        var counter = transaction.StringIncrementAsync(key);
        var expire = transaction.KeyExpireAsync(key, window, ExpireWhen.HasNoExpiry);
        var ttl = transaction.KeyTimeToLiveAsync(key);
        var execute = transaction.ExecuteAsync();
        await Task.WhenAll(execute, counter, expire, ttl).ConfigureAwait(false);
        if (await counter.ConfigureAwait(false) <= limit)
        {
            return null;
        }

        // Sin TTL (la clave quedó sin ventana) se bloquea por una ventana entera: nunca falla abierto.
        var remaining = await ttl.ConfigureAwait(false);
        return remaining is { } left && left > TimeSpan.Zero ? left : window;
    }
}
