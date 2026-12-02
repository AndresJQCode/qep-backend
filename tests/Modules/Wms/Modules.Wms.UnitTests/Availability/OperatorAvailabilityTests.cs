using Modules.Wms.Domain;
using Modules.Wms.Domain.Availability;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §4.3: las transiciones del estado del operario y lo que cada una guarda.</summary>
public sealed class OperatorAvailabilityTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Warehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid OtherWarehouse = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);
    private const string Device = "zebra-01";

    private static OperatorAvailability New() => OperatorAvailability.Create(Tenant, Member, Start);

    private static OperatorAvailabilityEvent? Change(
        OperatorAvailability row, OperatorAvailabilityState state, PauseReason? reason = null, Guid? warehouse = null, DateTimeOffset? at = null) =>
        row.Change(state, reason, warehouse ?? Warehouse, Device, AvailabilitySource.Operator, at ?? Start);

    [Fact]
    public void ANewRowIsOffShiftWithVersionZero()
    {
        var row = New();

        Assert.Equal(OperatorAvailabilityState.OffShift, row.State);
        Assert.Null(row.PauseReason);
        Assert.Null(row.WarehouseId);
        Assert.Null(row.ShiftStartedAt);
        Assert.Equal(0, row.Version);
    }

    // Spec 2026-12-01 §4.6 (S3): extender el turno sólo mueve la versión (para el aviso en vivo), sin cambiar el estado ni la hora del cambio.
    [Fact]
    public void TouchShiftOnlyBumpsTheVersion()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);
        var (state, changedAt, version) = (row.State, row.ChangedAt, row.Version);

        row.TouchShift();

        Assert.Equal((state, changedAt, version + 1), (row.State, row.ChangedAt, row.Version));
        Assert.Throws<InvalidOperationException>(() => New().TouchShift());
    }

    [Fact]
    public void OffShiftToPausedIsRejected()
    {
        var row = New();

        var error = Assert.Throws<WmsDomainException>(() => Change(row, OperatorAvailabilityState.Paused, PauseReason.Meal));

        Assert.Equal(WmsErrorCodes.AvailabilityInvalidTransition, error.Code);
        Assert.Equal(OperatorAvailabilityState.OffShift, row.State);
        Assert.Equal(0, row.Version);
    }

    [Fact]
    public void StartingAShiftSetsShiftStartedAt()
    {
        var row = New();
        var at = Start.AddMinutes(2);

        var recorded = Change(row, OperatorAvailabilityState.Available, at: at);

        Assert.NotNull(recorded);
        Assert.Equal(OperatorAvailabilityState.Available, row.State);
        Assert.Equal(at, row.ShiftStartedAt);
        Assert.Equal(at, row.ChangedAt);
        Assert.Equal(Warehouse, row.WarehouseId);
        Assert.Equal(Device, row.DeviceId);
        Assert.Equal(1, row.Version);
    }

    [Fact]
    public void RepeatingTheSameStateDoesNotBumpTheVersion()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);
        Change(row, OperatorAvailabilityState.Paused, PauseReason.Meal, at: Start.AddMinutes(5));
        var version = row.Version;
        var changedAt = row.ChangedAt;

        Assert.Null(Change(row, OperatorAvailabilityState.Paused, PauseReason.Meal, at: Start.AddMinutes(9)));
        Assert.Equal(version, row.Version);
        Assert.Equal(changedAt, row.ChangedAt);

        Assert.NotNull(Change(row, OperatorAvailabilityState.Paused, PauseReason.Meeting, at: Start.AddMinutes(10)));
        Assert.Equal(version + 1, row.Version);
        Assert.Equal(PauseReason.Meeting, row.PauseReason);
    }

    [Fact]
    public void OffShiftAgainIsANoOp()
    {
        var row = New();

        Assert.Null(Change(row, OperatorAvailabilityState.OffShift));
        Assert.Equal(0, row.Version);
    }

    [Fact]
    public void PausedRequiresAReasonAndOnlyPaused()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);

        Assert.Throws<ArgumentException>(() => Change(row, OperatorAvailabilityState.Paused));
        Assert.Throws<ArgumentException>(() => Change(row, OperatorAvailabilityState.Available, PauseReason.Meal, OtherWarehouse));
        Assert.Throws<ArgumentException>(() => Change(row, OperatorAvailabilityState.OffShift, PauseReason.Break));
        Assert.Equal(1, row.Version);
    }

    [Fact]
    public void InactivityIsAValidPauseReason()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);

        var recorded = Change(row, OperatorAvailabilityState.Paused, PauseReason.Inactivity);

        Assert.NotNull(recorded);
        Assert.Equal(PauseReason.Inactivity, row.PauseReason);
        Assert.Equal(AvailabilitySource.Operator, recorded.Source);
    }

    [Fact]
    public void PausingWithAShiftKeepsShiftStartedAtAndResumingKeepsItToo()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available, at: Start);
        Change(row, OperatorAvailabilityState.Paused, PauseReason.Break, at: Start.AddHours(1));
        Change(row, OperatorAvailabilityState.Available, at: Start.AddHours(2));

        Assert.Equal(Start, row.ShiftStartedAt);
        Assert.Null(row.PauseReason);
    }

    [Fact]
    public void LeavingKeepsTheWarehouseAndIgnoresTheOneItBrings()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);

        var recorded = Change(row, OperatorAvailabilityState.OffShift, warehouse: OtherWarehouse, at: Start.AddHours(8));

        Assert.NotNull(recorded);
        Assert.Equal(Warehouse, row.WarehouseId);
        Assert.Equal(Warehouse, recorded.WarehouseId);
        Assert.Equal(Start, row.ShiftStartedAt);
    }

    [Fact]
    public void ChangingTheWarehouseWhileAvailableIsAChange()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);

        Assert.NotNull(Change(row, OperatorAvailabilityState.Available, warehouse: OtherWarehouse));
        Assert.Equal(OtherWarehouse, row.WarehouseId);
        Assert.Equal(2, row.Version);
    }

    [Fact]
    public void AStateThatIsNotOffShiftNeedsAWarehouse()
    {
        var row = New();

        Assert.Throws<ArgumentException>(() =>
            row.Change(OperatorAvailabilityState.Available, null, null, Device, AvailabilitySource.Operator, Start));
    }

    [Fact]
    public void TheHistoryEntryCarriesWhatChangedAndWhoChangedIt()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);
        var at = Start.AddMinutes(30);

        var recorded = Change(row, OperatorAvailabilityState.Paused, PauseReason.Meal, at: at);

        Assert.NotNull(recorded);
        Assert.Equal(Tenant, recorded.TenantId);
        Assert.Equal(Member, recorded.MemberId);
        Assert.Equal(OperatorAvailabilityState.Paused, recorded.State);
        Assert.Equal(PauseReason.Meal, recorded.PauseReason);
        Assert.Equal(Warehouse, recorded.WarehouseId);
        Assert.Equal(Device, recorded.DeviceId);
        Assert.Equal(at, recorded.OccurredAt);
        Assert.NotEqual(Guid.Empty, recorded.Id);
    }

    [Fact]
    public void ASystemChangeHasNoDevice()
    {
        var row = New();
        Change(row, OperatorAvailabilityState.Available);

        var recorded = row.Change(OperatorAvailabilityState.OffShift, null, null, null, AvailabilitySource.System, Start.AddHours(8));

        Assert.NotNull(recorded);
        Assert.Null(recorded.DeviceId);
        Assert.Equal(AvailabilitySource.System, recorded.Source);
    }

    [Fact]
    public void AnOperatorChangeNeedsADevice()
    {
        var row = New();

        Assert.Throws<ArgumentException>(() =>
            row.Change(OperatorAvailabilityState.Available, null, Warehouse, " ", AvailabilitySource.Operator, Start));
    }

    [Fact]
    public void AChangeIsASignal()
    {
        var row = New();
        var at = Start.AddMinutes(3);

        Change(row, OperatorAvailabilityState.Available, at: at);

        Assert.Equal(at, row.SignalSeenAt);
        Assert.Null(row.SignalLostAt);
    }

    [Fact]
    public void NoSignalIsDerivedNeverStored()
    {
        // Spec §6.3: NoSignal es sólo de lectura. El enum guardado no lo tiene; el visible sí.
        Assert.DoesNotContain("NoSignal", Enum.GetNames<OperatorAvailabilityState>());
        Assert.Contains("NoSignal", Enum.GetNames<OperatorAvailabilityStatus>());

        var lost = Start.AddMinutes(20);
        Assert.Equal(OperatorAvailabilityStatus.NoSignal, OperatorAvailabilityStatuses.Derive(OperatorAvailabilityState.Available, lost));
        Assert.Equal(OperatorAvailabilityStatus.NoSignal, OperatorAvailabilityStatuses.Derive(OperatorAvailabilityState.Paused, lost));
        Assert.Equal(OperatorAvailabilityStatus.OffShift, OperatorAvailabilityStatuses.Derive(OperatorAvailabilityState.OffShift, lost));
        Assert.Equal(OperatorAvailabilityStatus.Available, OperatorAvailabilityStatuses.Derive(OperatorAvailabilityState.Available, null));
        Assert.Equal(OperatorAvailabilityStatus.Paused, OperatorAvailabilityStatuses.Derive(OperatorAvailabilityState.Paused, null));
    }

    [Fact]
    public void TheBoardOrderIsAvailablePausedNoSignalOffShift() =>
        Assert.Equal(
            [OperatorAvailabilityStatus.Available, OperatorAvailabilityStatus.Paused, OperatorAvailabilityStatus.NoSignal, OperatorAvailabilityStatus.OffShift],
            OperatorAvailabilityStatuses.BoardOrder);

    [Theory]
    [InlineData("Available", true)]
    [InlineData("Paused", true)]
    [InlineData("OffShift", true)]
    [InlineData("NoSignal", false)]
    [InlineData("available", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheExactNameOfAStoredStateParses(string? text, bool parses) =>
        Assert.Equal(parses, OperatorAvailabilityStates.TryParse(text, out _));

    [Theory]
    [InlineData("Meal", true)]
    [InlineData("Meeting", true)]
    [InlineData("Break", true)]
    [InlineData("Other", true)]
    [InlineData("Inactivity", true)]
    [InlineData("meal", false)]
    [InlineData("1", false)]
    [InlineData(null, false)]
    public void OnlyTheExactNameOfAReasonParses(string? text, bool parses) =>
        Assert.Equal(parses, PauseReasons.TryParse(text, out _));
}
