using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Wms.Application;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Infrastructure.Workers;
using Modules.Wms.UnitTests.Availability;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §5.3: la pasada del barrido de cierre con dobles. Un turno vencido que no se pudo cerrar (el cierre lanza, o la
/// revalidación lo saca) sigue vencido: si la pasada devolviera cero, <c>DoorbellPolling</c> repetiría sin esperar y el worker giraría en
/// caliente. La pasada que no avanzó pide como mínimo <see cref="ShiftCloseSweep.RetryPause"/>.
/// </summary>
public sealed class ShiftCloseSweepPaceTests
{
    private static readonly DateTimeOffset MorningCloses = new(2026, 11, 26, 19, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AvailabilityWorld> OnShiftAsync()
    {
        var world = new AvailabilityWorld();
        var schedule = WarehouseShiftSchedule.Create(TaskWorld.Tenant, world.WarehouseId, TaskWorld.Start);
        schedule.Replace(null, [new ShiftDefinition(null, "Mañana", new TimeOnly(6, 0), new TimeOnly(14, 0), [DayOfWeek.Thursday])], TaskWorld.Start);
        world.Schedules[world.WarehouseId] = schedule;
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        // Conectado: la señal no vence en esta pasada y su próximo vencimiento (10 min) no tapa el del cierre.
        world.Connected.Add(TaskWorld.Member);
        return world;
    }

    private static OperatorSignalSweeper Sweeper(AvailabilityWorld world, IWmsUnitOfWork closerUnitOfWork)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new OperatorSignalSweep(
            world.Repository(), world.Reachability(), world.Tasks.UnitOfWork(), NullLogger<OperatorSignalSweep>.Instance));
        services.AddScoped(_ => new ShiftCloseSweep(world.ShiftRepository(), new WmsShiftOptions { AutoCloseEnabled = true }));
        services.AddScoped(_ => new ShiftCloser(
            closerUnitOfWork, world.Repository(), world.ShiftRepository(), world.SettingsRepository(), new OperatorStopsWorking(world.Tasks.Repository())));
        var provider = services.BuildServiceProvider();
        return new OperatorSignalSweeper(
            null!, provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(new WmsWorkerOptions()), NullLogger<OperatorSignalSweeper>.Instance);
    }

    [Fact]
    public async Task AShiftThatAlwaysFailsToCloseDoesNotSpinTheLoop()
    {
        var world = await OnShiftAsync();

        var due = await Sweeper(world, new FailingUnitOfWork()).RunOnceAsync(MorningCloses, Ct);

        Assert.Equal(ShiftCloseSweep.RetryPause, due);
        Assert.True(Assert.Single(world.Shifts).IsOpen);
    }

    [Fact]
    public async Task APassThatClosedEverythingKeepsTheRealNextDue()
    {
        var world = await OnShiftAsync();

        var due = await Sweeper(world, world.Tasks.UnitOfWork()).RunOnceAsync(MorningCloses, Ct);

        Assert.False(Assert.Single(world.Shifts).IsOpen);
        Assert.Equal(TimeSpan.FromMinutes(10), due);
    }

    [Theory]
    [InlineData(null, false, null)]
    [InlineData(0, false, 0)]
    [InlineData(0, true, 15)]
    [InlineData(5, true, 15)]
    [InlineData(60, true, 60)]
    [InlineData(null, true, 15)]
    public void ThePaceFloorsOnlyAPassThatLeftSomethingDue(int? nextSeconds, bool stuck, int? expectedSeconds)
    {
        TimeSpan? next = nextSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

        var paced = ShiftCloseSweep.Pace(next, stuck);

        Assert.Equal(expectedSeconds is { } expected ? TimeSpan.FromSeconds(expected) : (TimeSpan?)null, paced);
    }

    private sealed class FailingUnitOfWork : IWmsUnitOfWork
    {
        public Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The database is down.");

        public Task LockAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task FlushAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public void DiscardPendingChanges()
        {
        }

        public Task<bool> TryLockDocumentAsync(Guid documentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task LockDocumentAsync(Guid documentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
