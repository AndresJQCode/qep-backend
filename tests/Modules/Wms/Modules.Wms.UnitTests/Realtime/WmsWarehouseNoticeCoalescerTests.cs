using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Spec 2026-11-28 §4.3: la primera señal de una bodega sale de inmediato y las que llegan dentro de la ventana se funden en una
/// sola al cerrarla.</summary>
public sealed class WmsWarehouseNoticeCoalescerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid WarehouseA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid WarehouseB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);

    private static (WmsWarehouseNoticeCoalescer Coalescer, RecordingPublisher Publisher, ManualTimeProvider Time) Build()
    {
        var publisher = new RecordingPublisher();
        var time = new ManualTimeProvider();
        return (new WmsWarehouseNoticeCoalescer(publisher, NullLogger<WmsWarehouseNoticeCoalescer>.Instance, time, Window), publisher, time);
    }

    [Fact]
    public async Task TheFirstSignalOfAWarehouseGoesOutAtOnce()
    {
        var (coalescer, publisher, _) = Build();

        coalescer.Notify(Tenant, WarehouseA);
        await publisher.WaitForAsync(1);

        var notice = Assert.Single(publisher.Sent);
        Assert.Equal($"wms:warehouse:{WarehouseA:D}", notice.Topic);
        Assert.Equal("wmsWarehouseTasksChanged", notice.Kind);
        Assert.Equal(Tenant, notice.TenantId);
    }

    [Fact]
    public async Task SignalsInsideTheWindowMergeIntoOneAtTheEnd()
    {
        var (coalescer, publisher, time) = Build();
        coalescer.Notify(Tenant, WarehouseA);
        await publisher.WaitForAsync(1);

        for (var index = 0; index < 20; index++)
        {
            coalescer.Notify(Tenant, WarehouseA);
        }

        Assert.Single(publisher.Sent);
        time.Advance(Window);
        await publisher.WaitForAsync(2);
        Assert.Equal(2, publisher.Sent.Count);
    }

    [Fact]
    public async Task AQuietWindowSendsNothingAndTheNextSignalGoesOutAtOnce()
    {
        var (coalescer, publisher, time) = Build();
        coalescer.Notify(Tenant, WarehouseA);
        await publisher.WaitForAsync(1);

        time.Advance(Window);
        Assert.Single(publisher.Sent);

        coalescer.Notify(Tenant, WarehouseA);
        await publisher.WaitForAsync(2);
        Assert.Equal(2, publisher.Sent.Count);
    }

    [Fact]
    public async Task EachWarehouseHasItsOwnWindow()
    {
        var (coalescer, publisher, _) = Build();

        coalescer.Notify(Tenant, WarehouseA);
        coalescer.Notify(Tenant, WarehouseB);
        await publisher.WaitForAsync(2);

        Assert.Equal(2, publisher.Sent.Count);
    }

    [Fact]
    public async Task AFailingPublisherNeverEscapes()
    {
        var (coalescer, publisher, _) = Build();
        publisher.Fail = true;

        coalescer.Notify(Tenant, WarehouseA);
        await publisher.WaitForAsync(1);

        // Si lo anterior hubiera lanzado, el proceso estaría muerto; la siguiente señal sigue funcionando.
        publisher.Fail = false;
        coalescer.Notify(Tenant, WarehouseB);
        await publisher.WaitForAsync(2);
        Assert.Single(publisher.Sent);
    }

    private sealed class RecordingPublisher : IRealtimePublisher
    {
        private readonly List<(Guid TenantId, string Topic, string Kind)> _sent = [];
        private int _calls;

        public bool Fail { get; set; }

        public IReadOnlyList<(Guid TenantId, string Topic, string Kind)> Sent
        {
            get
            {
                lock (_sent)
                {
                    return [.. _sent];
                }
            }
        }

        public Task PublishAsync(Guid tenantId, string topic, string kind, object payload, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            if (Fail)
            {
                throw new InvalidOperationException("pg_notify failed");
            }

            lock (_sent)
            {
                _sent.Add((tenantId, topic, kind));
            }

            return Task.CompletedTask;
        }

        public async Task WaitForAsync(int calls)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref _calls) < calls && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.True(Volatile.Read(ref _calls) >= calls, $"Expected {calls} publications, got {_calls}.");
        }
    }

    /// <summary>Un reloj que sólo avanza cuando la prueba lo manda: el temporizador de la ventana dispara al cumplirse.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, _now + dueTime);
            lock (_timers)
            {
                _timers.Add(timer);
            }

            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
            List<ManualTimer> due;
            lock (_timers)
            {
                due = [.. _timers.Where(timer => !timer.Disposed && timer.DueAt <= _now)];
            }

            foreach (var timer in due)
            {
                timer.Fire();
            }
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, DateTimeOffset dueAt) : ITimer
    {
        public DateTimeOffset DueAt { get; private set; } = dueAt;

        public bool Disposed { get; private set; }

        public void Fire()
        {
            Disposed = true;
            callback(state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
