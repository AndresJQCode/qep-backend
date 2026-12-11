using Modules.Buyers.Application;

namespace Bootstrapper.Valkey.RateLimiting;

/// <summary>
/// El contador de fallos del login del comprador en memoria del pod: el de hoy con <c>Valkey:Areas:RateLimiting</c> apagado y el
/// respaldo de <see cref="ValkeyBuyerLoginThrottle"/> cuando Valkey no responde. Ventana fija que empieza en el primer fallo
/// (<see cref="BuyerLoginLockout.Window"/>); con <see cref="BuyerLoginLockout.MaxFailures"/> fallos el correo queda bloqueado hasta
/// que la ventana vence. Acotado: al llegar al tope barre lo vencido y, si sigue lleno, saca la ventana que vence primero.
/// </summary>
/// <remarks>
/// Con más de una réplica cada pod cuenta aparte: el interruptor de RateLimiting es prerrequisito de <c>replicas &gt; 1</c>
/// (<c>MultiReplicaInventory.SharedStateSwitches</c>).
/// </remarks>
internal sealed class MemoryBuyerLoginThrottle : IBuyerLoginThrottle
{
    private const int DefaultMaxEntries = 10_000;

    private readonly TimeProvider _time;
    private readonly int _maxEntries;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public MemoryBuyerLoginThrottle(TimeProvider time)
        : this(time, DefaultMaxEntries)
    {
    }

    /// <param name="maxEntries">Tope de correos con fallos. Las pruebas lo bajan para forzar el barrido.</param>
    internal MemoryBuyerLoginThrottle(TimeProvider time, int maxEntries)
    {
        _time = time;
        _maxEntries = maxEntries;
    }

    /// <summary>Cuántos correos tienen fallos guardados. Sólo para las pruebas.</summary>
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

    public Task<TimeSpan?> GetLockRemainingAsync(string emailKey, CancellationToken cancellationToken) =>
        Task.FromResult(LockRemaining(emailKey));

    public Task RecordFailureAsync(string emailKey, CancellationToken cancellationToken)
    {
        RecordFailure(emailKey);
        return Task.CompletedTask;
    }

    public Task ClearAsync(string emailKey, CancellationToken cancellationToken)
    {
        Clear(emailKey);
        return Task.CompletedTask;
    }

    internal TimeSpan? LockRemaining(string emailKey)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (!_entries.TryGetValue(emailKey, out var entry))
            {
                return null;
            }

            if (now >= entry.WindowEnd)
            {
                _entries.Remove(emailKey);
                return null;
            }

            return entry.Failures >= BuyerLoginLockout.MaxFailures ? entry.WindowEnd - now : null;
        }
    }

    internal void RecordFailure(string emailKey)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(emailKey, out var entry) && now < entry.WindowEnd)
            {
                _entries[emailKey] = entry with { Failures = entry.Failures + 1 };
                return;
            }

            if (_entries.Count >= _maxEntries && !_entries.ContainsKey(emailKey))
            {
                MakeRoom(now);
            }

            _entries[emailKey] = new Entry(1, now + BuyerLoginLockout.Window);
        }
    }

    internal void Clear(string emailKey)
    {
        lock (_gate)
        {
            _entries.Remove(emailKey);
        }
    }

    private void MakeRoom(DateTimeOffset now)
    {
        foreach (var expired in _entries.Where(pair => now >= pair.Value.WindowEnd).Select(pair => pair.Key).ToList())
        {
            _entries.Remove(expired);
        }

        if (_entries.Count >= _maxEntries)
        {
            _entries.Remove(_entries.MinBy(pair => pair.Value.WindowEnd).Key);
        }
    }

    private sealed record Entry(int Failures, DateTimeOffset WindowEnd);
}
