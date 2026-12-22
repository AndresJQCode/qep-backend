using System.Diagnostics.Metrics;
using BuildingBlocks.Application;

namespace Bootstrapper.UnitTests.Workers;

/// <summary>
/// El ciclo común de los workers periódicos (tarjeta 594): cuándo corre el primer tick, qué pasa con un error, con una cancelación ajena y
/// con el apagado, y cómo se mide cada tick. El tiempo lo gobierna <see cref="ManualTimeProvider"/>: ninguna prueba espera de verdad.
/// </summary>
public sealed class PeriodicLoopTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ImmediateScheduleRunsBeforeTheFirstInterval()
    {
        using var run = new Run(PeriodicSchedule.Immediately(nameof(ImmediateScheduleRunsBeforeTheFirstInterval), Interval));
        var start = run.Time.GetUtcNow();

        await run.NextTickAsync();

        Assert.Equal([start], run.TickTimes);

        await run.Time.WaitForActiveTimersAsync(1, run.Token);
        run.Time.Advance(Interval);
        await run.NextTickAsync();

        Assert.Equal([start, start + Interval], run.TickTimes);
    }

    [Fact]
    public async Task AfterIntervalScheduleWaitsOneInterval()
    {
        using var run = new Run(PeriodicSchedule.AfterInterval(nameof(AfterIntervalScheduleWaitsOneInterval), Interval));
        var start = run.Time.GetUtcNow();

        await run.Time.WaitForActiveTimersAsync(1, run.Token);
        run.Time.Advance(Interval - TimeSpan.FromSeconds(1));
        run.Time.Advance(TimeSpan.FromSeconds(1));
        await run.NextTickAsync();

        // El primer tick cayó al cumplirse el primer intervalo, no antes.
        Assert.Equal([start + Interval], run.TickTimes);
    }

    [Fact]
    public async Task AfterDelayScheduleRunsAfterTheDelay()
    {
        var delay = TimeSpan.FromSeconds(30);
        using var run = new Run(PeriodicSchedule.AfterDelay(nameof(AfterDelayScheduleRunsAfterTheDelay), delay, Interval));
        var start = run.Time.GetUtcNow();

        await run.Time.WaitForActiveTimersAsync(1, run.Token);
        run.Time.Advance(delay);
        await run.NextTickAsync();

        Assert.Equal([start + delay], run.TickTimes);

        // Pasada la espera inicial, el intervalo cuenta desde ahí.
        await run.Time.WaitForActiveTimersAsync(1, run.Token);
        run.Time.Advance(Interval);
        await run.NextTickAsync();

        Assert.Equal([start + delay, start + delay + Interval], run.TickTimes);
    }

    [Fact]
    public async Task AFailedTickIsReportedAndTheNextOneRuns()
    {
        var boom = new InvalidOperationException("boom");
        using var run = new Run(
            PeriodicSchedule.Immediately(nameof(AFailedTickIsReportedAndTheNextOneRuns), Interval),
            (tickNumber, _) => tickNumber == 1 ? throw boom : Task.CompletedTask);

        await run.NextTickAsync();
        await run.Time.WaitForActiveTimersAsync(1, run.Token);
        run.Time.Advance(Interval);
        await run.NextTickAsync();

        Assert.Same(boom, Assert.Single(run.Failures));
        Assert.Equal(2, run.TickTimes.Count);
    }

    [Fact]
    public async Task ACancellationThatIsNotTheShutdownIsReportedAndTheLoopGoesOn()
    {
        // Un timeout HTTP llega como TaskCanceledException sin que nadie haya apagado el host.
        var timeout = new TaskCanceledException("the HTTP call timed out");
        using var run = new Run(
            PeriodicSchedule.Immediately(nameof(ACancellationThatIsNotTheShutdownIsReportedAndTheLoopGoesOn), Interval),
            (tickNumber, _) => tickNumber == 1 ? throw timeout : Task.CompletedTask);

        await run.NextTickAsync();
        await run.Time.WaitForActiveTimersAsync(1, run.Token);
        run.Time.Advance(Interval);
        await run.NextTickAsync();

        Assert.Same(timeout, Assert.Single(run.Failures));
        Assert.False(run.Loop.IsCompleted);
        Assert.Equal(2, run.TickTimes.Count);
    }

    public enum StopPoint
    {
        DuringTheDelay,
        DuringATick,
        DuringTheWait,
    }

    [Theory]
    [InlineData(StopPoint.DuringTheDelay)]
    [InlineData(StopPoint.DuringATick)]
    [InlineData(StopPoint.DuringTheWait)]
    public async Task StoppingDuringTheDelayATickOrTheWaitEndsWithoutThrowing(StopPoint stopPoint)
    {
        var name = $"{nameof(StoppingDuringTheDelayATickOrTheWaitEndsWithoutThrowing)}-{stopPoint}";
        var schedule = stopPoint == StopPoint.DuringTheDelay
            ? PeriodicSchedule.AfterDelay(name, TimeSpan.FromMinutes(1), Interval)
            : PeriodicSchedule.Immediately(name, Interval);
        using var run = new Run(
            schedule,
            (_, _) => Task.CompletedTask,
            stopPoint == StopPoint.DuringATick ? async token => await Task.Delay(Timeout.InfiniteTimeSpan, token) : null);

        switch (stopPoint)
        {
            case StopPoint.DuringTheDelay:
                await run.Time.WaitForActiveTimersAsync(1, run.Token);
                break;
            case StopPoint.DuringATick:
                await run.NextTickAsync();
                break;
            case StopPoint.DuringTheWait:
                await run.NextTickAsync();
                await run.Time.WaitForActiveTimersAsync(1, run.Token);
                break;
        }

        await run.StopAsync();

        Assert.Equal(TaskStatus.RanToCompletion, run.Loop.Status);
        Assert.Empty(run.Failures);
    }

    [Fact]
    public async Task EachTickIsMeasuredWithItsWorkerAndOutcome()
    {
        var worker = nameof(EachTickIsMeasuredWithItsWorkerAndOutcome);
        var measurements = new List<(double Seconds, string? Worker, string? Outcome)>();

        // El ciclo mide el tick después de que el cuerpo termina: el reloj manual no puede avanzar hasta que esa medida esté registrada.
        using var measured = new SemaphoreSlim(0);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == PeriodicLoop.MeterName && instrument.Name == PeriodicLoop.TickDurationName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            string? tagWorker = null;
            string? tagOutcome = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "worker")
                {
                    tagWorker = tag.Value as string;
                }
                else if (tag.Key == "outcome")
                {
                    tagOutcome = tag.Value as string;
                }
            }

            if (tagWorker == worker)
            {
                lock (measurements)
                {
                    measurements.Add((value, tagWorker, tagOutcome));
                }

                measured.Release();
            }
        });
        listener.Start();

        using var run = new Run(
            PeriodicSchedule.Immediately(worker, Interval),
            (tickNumber, time) =>
            {
                // La duración la da el reloj manual: el tick "tarda" 3 s el primero y 5 s el segundo.
                time.Advance(TimeSpan.FromSeconds(tickNumber == 1 ? 3 : 5));
                return tickNumber == 1 ? Task.CompletedTask : throw new InvalidOperationException("boom");
            });

        await run.NextTickAsync();
        await measured.WaitAsync(run.Token);
        await run.Time.WaitForActiveTimersAsync(1, run.Token);
        run.Time.Advance(Interval);
        await run.NextTickAsync();
        await measured.WaitAsync(run.Token);
        await run.StopAsync();

        (double Seconds, string? Worker, string? Outcome)[] seen;
        lock (measurements)
        {
            seen = [.. measurements];
        }

        Assert.Equal([(3d, worker, "ok"), (5d, worker, "failed")], seen);
    }

    /// <summary>Un ciclo en marcha con el reloj manual. <see cref="NextTickAsync"/> espera, con un tope, a que corra el siguiente tick.</summary>
    private sealed class Run : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenSource _patience = new(Patience);
        private readonly SemaphoreSlim _ticked = new(0);
        private readonly List<DateTimeOffset> _tickTimes = [];
        private readonly List<Exception> _failures = [];
        private int _tickCount;

        public Run(PeriodicSchedule schedule, Func<int, ManualTimeProvider, Task>? onTick = null, Func<CancellationToken, Task>? tickBody = null)
        {
            Time = new ManualTimeProvider();
            Loop = PeriodicLoop.RunAsync(
                schedule,
                async token =>
                {
                    int number;
                    lock (_tickTimes)
                    {
                        _tickTimes.Add(Time.GetUtcNow());
                        number = ++_tickCount;
                    }

                    _ticked.Release();
                    if (onTick is not null)
                    {
                        await onTick(number, Time);
                    }

                    if (tickBody is not null)
                    {
                        await tickBody(token);
                    }
                },
                exception =>
                {
                    lock (_failures)
                    {
                        _failures.Add(exception);
                    }
                },
                _stop.Token,
                Time);
        }

        public ManualTimeProvider Time { get; }

        public Task Loop { get; }

        public CancellationToken Token => _patience.Token;

        public IReadOnlyList<DateTimeOffset> TickTimes
        {
            get
            {
                lock (_tickTimes)
                {
                    return [.. _tickTimes];
                }
            }
        }

        public IReadOnlyList<Exception> Failures
        {
            get
            {
                lock (_failures)
                {
                    return [.. _failures];
                }
            }
        }

        public Task NextTickAsync() => _ticked.WaitAsync(_patience.Token);

        public async Task StopAsync()
        {
            await _stop.CancelAsync();
            await Loop.WaitAsync(_patience.Token);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _stop.Dispose();
            _patience.Dispose();
            _ticked.Dispose();
        }
    }
}
