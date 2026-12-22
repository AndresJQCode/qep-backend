namespace Bootstrapper.UnitTests.Workers;

/// <summary>El reloj de las pruebas de los ciclos periódicos: el tiempo sólo avanza con <see cref="Advance"/>, así que ninguna prueba espera
/// de verdad. Gobierna <c>Task.Delay</c>, <c>PeriodicTimer</c> y la medida de duración (<see cref="GetTimestamp"/>).</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private int _created;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override long GetTimestamp() => GetUtcNow().Ticks;

    /// <summary>Cuántos temporizadores se han creado, vivos o no.</summary>
    public int TimersCreated => Volatile.Read(ref _created);

    /// <summary>Cuántos temporizadores siguen armados (no se han dispuesto ni cumplido sin repetición).</summary>
    public int ActiveTimers
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count;
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        Interlocked.Increment(ref _created);
        return timer;
    }

    /// <summary>Avanza el reloj y dispara, en orden, cada temporizador que se cumple en el camino.</summary>
    public void Advance(TimeSpan by)
    {
        var target = GetUtcNow() + by;
        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(timer => timer.Due <= target).OrderBy(timer => timer.Due).FirstOrDefault();
                if (next is null)
                {
                    _now = target;
                    return;
                }

                _now = next.Due > _now ? next.Due : _now;
            }

            next.Fire();
        }
    }

    /// <summary>Espera, sin plazos fijos, a que haya al menos <paramref name="count"/> temporizadores armados: el ciclo ya llegó a su espera.</summary>
    public async Task WaitForActiveTimersAsync(int count, CancellationToken cancellationToken)
    {
        while (ActiveTimers < count)
        {
            await Task.Delay(1, cancellationToken);
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
                _period = period;
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    return true;
                }

                Due = owner._now + dueTime;
                owner._timers.Add(this);
                return true;
            }
        }

        public void Fire()
        {
            lock (owner._gate)
            {
                if (_period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero)
                {
                    owner._timers.Remove(this);
                }
                else
                {
                    Due += _period;
                }
            }

            callback(state);
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
