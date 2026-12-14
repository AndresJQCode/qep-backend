using Modules.Buyers.Application;

namespace Bootstrapper.Valkey.RateLimiting;

/// <summary>
/// Los contadores de intentos del login del comprador en memoria del pod: los de hoy con <c>Valkey:Areas:RateLimiting</c> apagado y el
/// respaldo de <see cref="ValkeyBuyerLoginThrottle"/> cuando Valkey no responde. Son dos tablas de ventana fija desde el primer
/// intento: la del par correo + IP (<see cref="BuyerLoginLockout.MaxFailures"/> en <see cref="BuyerLoginLockout.Window"/>) y la del
/// correo (<see cref="BuyerLoginLockout.EmailMaxAttempts"/> en <see cref="BuyerLoginLockout.EmailWindow"/>), a la que sólo llega el
/// intento que el par dejó pasar. Contar y decidir ocurren bajo un mismo <c>lock</c>, así que las peticiones concurrentes no
/// superan los topes.
/// </summary>
/// <remarks>
/// Este adaptador es el respaldo sin Valkey (área apagada, o Valkey caído): con más de una réplica rige el de Valkey, y cada pod
/// cuenta aparte con éste; el interruptor de RateLimiting es prerrequisito de <c>replicas &gt; 1</c>
/// (<c>MultiReplicaInventory.SharedStateSwitches</c>). Cada tabla está acotada: llena, primero barre las ventanas vencidas y, si sigue
/// llena, expulsa la entrada <b>no bloqueada</b> (por debajo de su tope) de ventana más antigua; nunca expulsa una bloqueada (un
/// atacante vaciaría un bloqueo con muchas IPs o correos). Si TODOS los pares están bloqueados, el intento se salta el par y lo
/// decide el tope del correo, para que llenar la tabla desde muchas IPs no deje sin login a nadie. Si TODOS los correos lo están, la
/// clave nueva falla cerrada con un <see cref="FullTableRetryAfter"/> corto.
/// </remarks>
internal sealed class MemoryBuyerLoginThrottle : IBuyerLoginThrottle
{
    private const int DefaultMaxEntries = 10_000;

    /// <summary>El <c>Retry-After</c> de un correo nuevo que no cabe porque todas las ventanas de la tabla siguen vivas.</summary>
    internal static readonly TimeSpan FullTableRetryAfter = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _time;
    private readonly Dictionary<(string Email, string Visitor), Entry> _visitors = [];
    private readonly Dictionary<string, Entry> _emails = new(StringComparer.Ordinal);
    private readonly Bounds _visitorBounds;
    private readonly Bounds _emailBounds;
    private readonly object _gate = new();

    public MemoryBuyerLoginThrottle(TimeProvider time)
        : this(time, DefaultMaxEntries, DefaultMaxEntries)
    {
    }

    /// <param name="maxVisitorEntries">Tope de pares correo + IP con intentos. Las pruebas lo bajan para llenar la tabla.</param>
    /// <param name="maxEmailEntries">Tope de correos con intentos.</param>
    internal MemoryBuyerLoginThrottle(TimeProvider time, int maxVisitorEntries, int maxEmailEntries)
    {
        _time = time;
        _visitorBounds = new(BuyerLoginLockout.MaxFailures, BuyerLoginLockout.Window, maxVisitorEntries);
        _emailBounds = new(BuyerLoginLockout.EmailMaxAttempts, BuyerLoginLockout.EmailWindow, maxEmailEntries);
    }

    /// <summary>Cuántos pares correo + IP tienen intentos guardados. Sólo para las pruebas.</summary>
    internal int VisitorCount
    {
        get
        {
            lock (_gate)
            {
                return _visitors.Count;
            }
        }
    }

    /// <summary>Cuántos correos tienen intentos guardados. Sólo para las pruebas.</summary>
    internal int EmailCount
    {
        get
        {
            lock (_gate)
            {
                return _emails.Count;
            }
        }
    }

    public Task<TimeSpan?> TryReserveAttemptAsync(string emailKey, string visitorKey, CancellationToken cancellationToken) =>
        Task.FromResult(TryReserve(emailKey, visitorKey));

    public Task ClearVisitorAsync(string emailKey, string visitorKey, CancellationToken cancellationToken)
    {
        ClearVisitor(emailKey, visitorKey);
        return Task.CompletedTask;
    }

    public Task ClearAfterResetAsync(string emailKey, string visitorKey, CancellationToken cancellationToken)
    {
        ClearAfterReset(emailKey, visitorKey);
        return Task.CompletedTask;
    }

    internal TimeSpan? TryReserve(string emailKey, string visitorKey)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            // Con la tabla de pares llena de bloqueados no hay conteo del par: decide el tope del correo.
            if (TryCount(_visitors, (emailKey, visitorKey), _visitorBounds, now, out var visitorLock) && visitorLock is not null)
            {
                return visitorLock;
            }

            return TryCount(_emails, emailKey, _emailBounds, now, out var emailLock) ? emailLock : FullTableRetryAfter;
        }
    }

    internal void ClearVisitor(string emailKey, string visitorKey)
    {
        lock (_gate)
        {
            _visitors.Remove((emailKey, visitorKey));
        }
    }

    internal void ClearAfterReset(string emailKey, string visitorKey)
    {
        lock (_gate)
        {
            _visitors.Remove((emailKey, visitorKey));
            _emails.Remove(emailKey);
        }
    }

    // Cuenta un intento en una tabla, bajo _gate. retryAfter es null si cabe en el tope; si no, lo que falta de la ventana.
    // Devuelve false, sin contar, si la clave es nueva y la tabla está llena de bloqueados.
    private static bool TryCount<TKey>(
        Dictionary<TKey, Entry> entries, TKey key, Bounds bounds, DateTimeOffset now, out TimeSpan? retryAfter)
        where TKey : notnull
    {
        retryAfter = null;
        if (entries.TryGetValue(key, out var entry) && now < entry.WindowEnd)
        {
            var attempts = entry.Attempts + 1;
            entries[key] = entry with { Attempts = attempts };
            retryAfter = attempts > bounds.Limit ? entry.WindowEnd - now : null;
            return true;
        }

        if (entries.Count >= bounds.MaxEntries && !entries.ContainsKey(key))
        {
            SweepExpired(entries, now);
            if (entries.Count >= bounds.MaxEntries && !EvictOldestUnlocked(entries, bounds.Limit))
            {
                return false;
            }
        }

        entries[key] = new Entry(1, now + bounds.Window);
        return true;
    }

    private static void SweepExpired<TKey>(Dictionary<TKey, Entry> entries, DateTimeOffset now)
        where TKey : notnull
    {
        foreach (var expired in entries.Where(pair => now >= pair.Value.WindowEnd).Select(pair => pair.Key).ToList())
        {
            entries.Remove(expired);
        }
    }

    private static bool EvictOldestUnlocked<TKey>(Dictionary<TKey, Entry> entries, int limit)
        where TKey : notnull
    {
        var candidates = entries.Where(pair => pair.Value.Attempts < limit).ToList();
        if (candidates.Count == 0)
        {
            return false;
        }

        entries.Remove(candidates.MinBy(pair => pair.Value.WindowEnd).Key);
        return true;
    }

    private sealed record Bounds(int Limit, TimeSpan Window, int MaxEntries);

    private sealed record Entry(int Attempts, DateTimeOffset WindowEnd);
}
