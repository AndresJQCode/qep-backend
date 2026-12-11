using Modules.Buyers.Application;

namespace Bootstrapper.Valkey.RateLimiting;

/// <summary>
/// El contador de intentos del login del comprador en memoria del pod: el de hoy con <c>Valkey:Areas:RateLimiting</c> apagado y el
/// respaldo de <see cref="ValkeyBuyerLoginThrottle"/> cuando Valkey no responde. Ventana fija que empieza en el primer intento
/// (<see cref="BuyerLoginLockout.Window"/>); el intento número <see cref="BuyerLoginLockout.MaxFailures"/> + 1 de la ventana queda
/// bloqueado hasta que ésta vence. Contar y decidir ocurren bajo un mismo <c>lock</c>, así que las peticiones concurrentes no
/// superan el tope.
/// </summary>
/// <remarks>
/// Acotado y **cerrado**: con la tabla llena sólo se barren las ventanas vencidas; nunca se expulsa una entrada dentro de su
/// ventana (un atacante vaciaría un bloqueo con muchos correos). Si no cabe una clave nueva, se trata como limitada con un
/// <see cref="FullTableRetryAfter"/> corto. Con más de una réplica cada pod cuenta aparte: el interruptor de RateLimiting es
/// prerrequisito de <c>replicas &gt; 1</c> (<c>MultiReplicaInventory.SharedStateSwitches</c>).
/// </remarks>
internal sealed class MemoryBuyerLoginThrottle : IBuyerLoginThrottle
{
    private const int DefaultMaxEntries = 10_000;

    /// <summary>El <c>Retry-After</c> de una clave nueva que no cabe porque todas las ventanas de la tabla siguen vivas.</summary>
    internal static readonly TimeSpan FullTableRetryAfter = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _time;
    private readonly int _maxEntries;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public MemoryBuyerLoginThrottle(TimeProvider time)
        : this(time, DefaultMaxEntries)
    {
    }

    /// <param name="maxEntries">Tope de correos con intentos. Las pruebas lo bajan para llenar la tabla.</param>
    internal MemoryBuyerLoginThrottle(TimeProvider time, int maxEntries)
    {
        _time = time;
        _maxEntries = maxEntries;
    }

    /// <summary>Cuántos correos tienen intentos guardados. Sólo para las pruebas.</summary>
    internal int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public Task<TimeSpan?> TryReserveAttemptAsync(string emailKey, CancellationToken cancellationToken) =>
        Task.FromResult(TryReserve(emailKey));

    public Task ClearAsync(string emailKey, CancellationToken cancellationToken)
    {
        Clear(emailKey);
        return Task.CompletedTask;
    }

    internal TimeSpan? TryReserve(string emailKey)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(emailKey, out var entry) && now < entry.WindowEnd)
            {
                var attempts = entry.Attempts + 1;
                _entries[emailKey] = entry with { Attempts = attempts };
                return attempts > BuyerLoginLockout.MaxFailures ? entry.WindowEnd - now : null;
            }

            if (_entries.Count >= _maxEntries && !_entries.ContainsKey(emailKey))
            {
                SweepExpired(now);
                if (_entries.Count >= _maxEntries)
                {
                    return FullTableRetryAfter;
                }
            }

            _entries[emailKey] = new Entry(1, now + BuyerLoginLockout.Window);
            return null;
        }
    }

    internal void Clear(string emailKey)
    {
        lock (_gate)
        {
            _entries.Remove(emailKey);
        }
    }

    private void SweepExpired(DateTimeOffset now)
    {
        foreach (var expired in _entries.Where(pair => now >= pair.Value.WindowEnd).Select(pair => pair.Key).ToList())
        {
            _entries.Remove(expired);
        }
    }

    private sealed record Entry(int Attempts, DateTimeOffset WindowEnd);
}
