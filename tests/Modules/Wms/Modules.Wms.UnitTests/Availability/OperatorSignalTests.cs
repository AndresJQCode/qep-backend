using Modules.Wms.Domain.Availability;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §6.3 (R3): la señal del operario. «Sin señal» es derivado y lo marca el barrido; cualquier señal lo limpia. Ninguna
/// transición de señal sube la versión ni va al historial (son ruido), pero el tablero de su bodega se entera.</summary>
public sealed class OperatorSignalTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Warehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 13, 0, 0, TimeSpan.Zero);

    private static OperatorAvailability OnShift(OperatorAvailabilityState state = OperatorAvailabilityState.Available)
    {
        var row = OperatorAvailability.Create(Tenant, Member, Start);
        row.Change(OperatorAvailabilityState.Available, null, Warehouse, "zebra-01", AvailabilitySource.Operator, Start);
        if (state == OperatorAvailabilityState.Paused)
        {
            row.Change(state, PauseReason.Meal, Warehouse, "zebra-01", AvailabilitySource.Operator, Start);
        }
        else if (state == OperatorAvailabilityState.OffShift)
        {
            row.Change(state, null, null, "zebra-01", AvailabilitySource.Operator, Start);
        }

        return row;
    }

    [Fact]
    public void LosingTheSignalMarksItWithoutBumpingTheVersion()
    {
        var row = OnShift();
        var version = row.Version;
        var at = Start.AddMinutes(12);

        Assert.True(row.LoseSignal(at));

        Assert.Equal(at, row.SignalLostAt);
        Assert.Equal(version, row.Version);
        Assert.Equal(OperatorAvailabilityStatus.NoSignal, OperatorAvailabilityStatuses.Derive(row.State, row.SignalLostAt));
    }

    [Fact]
    public void LosingItTwiceKeepsTheFirstMoment()
    {
        var row = OnShift(OperatorAvailabilityState.Paused);
        row.LoseSignal(Start.AddMinutes(12));

        Assert.False(row.LoseSignal(Start.AddMinutes(30)));
        Assert.Equal(Start.AddMinutes(12), row.SignalLostAt);
    }

    [Fact]
    public void OffShiftHasNoSignalToLose()
    {
        var row = OnShift(OperatorAvailabilityState.OffShift);

        Assert.False(row.LoseSignal(Start.AddMinutes(12)));
        Assert.Null(row.SignalLostAt);
    }

    [Fact]
    public void ASignalStampsTheTimeAndRecovers()
    {
        var row = OnShift();
        row.LoseSignal(Start.AddMinutes(12));
        var version = row.Version;

        Assert.True(row.SeeSignal(Start.AddMinutes(20)));

        Assert.Null(row.SignalLostAt);
        Assert.Equal(Start.AddMinutes(20), row.SignalSeenAt);
        Assert.Equal(version, row.Version);
    }

    [Fact]
    public void ASignalWithoutALossOnlyStampsTheTime()
    {
        var row = OnShift();

        Assert.False(row.SeeSignal(Start.AddMinutes(5)));
        Assert.Equal(Start.AddMinutes(5), row.SignalSeenAt);
    }

    [Fact]
    public void AnOlderSignalNeverMovesTheTimeBack()
    {
        var row = OnShift();
        row.SeeSignal(Start.AddMinutes(5));

        row.SeeSignal(Start.AddMinutes(1));

        Assert.Equal(Start.AddMinutes(5), row.SignalSeenAt);
    }

    [Fact]
    public void LosingOrRecoveringTheSignalTouchesTheBoardButNotTheMember()
    {
        var lost = WmsAvailabilityNoticePlanner.Plan(
            new AvailabilitySnapshot(Tenant, Member, Warehouse, 3), new AvailabilitySnapshot(Tenant, Member, Warehouse, 3, SignalLost: true));
        var recovered = WmsAvailabilityNoticePlanner.Plan(
            new AvailabilitySnapshot(Tenant, Member, Warehouse, 3, SignalLost: true), new AvailabilitySnapshot(Tenant, Member, Warehouse, 3));

        Assert.Empty(lost.Members);
        Assert.Equal([new WarehouseTouch(Tenant, Warehouse)], lost.Boards);
        Assert.Empty(recovered.Members);
        Assert.Equal([new WarehouseTouch(Tenant, Warehouse)], recovered.Boards);
    }

    [Fact]
    public void AStampWithoutAStatusChangeNoticesNobody() =>
        Assert.Empty(WmsAvailabilityNoticePlanner.Plan(
            new AvailabilitySnapshot(Tenant, Member, Warehouse, 3), new AvailabilitySnapshot(Tenant, Member, Warehouse, 3)).Boards);
}
