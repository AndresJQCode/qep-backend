using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §4.4 y §5.1 (R2): el modo de asignación por tipo de tarea y los umbrales por tenant.</summary>
public sealed class AssignmentModeTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<WarehouseTaskType> EveryType() => [.. Enum.GetValues<WarehouseTaskType>()];

    [Theory]
    [MemberData(nameof(EveryType))]
    public void EveryTaskTypeHasADefaultAssignmentMode(WarehouseTaskType type) =>
        Assert.Equal(TaskAssignmentMode.Free, AssignmentModePolicy.Default(type));

    [Fact]
    public void AnUnknownTypeHasNoDefault() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AssignmentModePolicy.Default((WarehouseTaskType)99));

    [Theory]
    [InlineData("Automatic", true)]
    [InlineData("Manual", true)]
    [InlineData("Free", true)]
    [InlineData("free", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheExactNameOfAModeParses(string? text, bool parses) =>
        Assert.Equal(parses, TaskAssignmentModes.TryParse(text, out _));

    [Fact]
    public void EveryTypeResolvesToItsRowOrItsDefault()
    {
        var modes = AssignmentModePolicy.Resolve(new Dictionary<WarehouseTaskType, TaskAssignmentMode>
        {
            [WarehouseTaskType.Count] = TaskAssignmentMode.Manual,
            [WarehouseTaskType.Putaway] = TaskAssignmentMode.Automatic,
        });

        Assert.Equal(
            [
                (WarehouseTaskType.Move, TaskAssignmentMode.Free),
                (WarehouseTaskType.Count, TaskAssignmentMode.Manual),
                (WarehouseTaskType.Putaway, TaskAssignmentMode.Automatic),
                (WarehouseTaskType.Replenish, TaskAssignmentMode.Free),
                // T6 (V-7): el picking aparece solo en la configuración, con su valor por defecto.
                (WarehouseTaskType.Pick, TaskAssignmentMode.Free),
                // T7: el empaque también, con su valor por defecto.
                (WarehouseTaskType.Pack, TaskAssignmentMode.Free),
                // T7b: el alistamiento también.
                (WarehouseTaskType.Stage, TaskAssignmentMode.Free),
                // T7c: la Exchange del producto equivocado también.
                (WarehouseTaskType.Exchange, TaskAssignmentMode.Free),
                // T8: el cruce desde el muelle también.
                (WarehouseTaskType.CrossDock, TaskAssignmentMode.Free),
            ],
            modes.Select(pair => (pair.Key, pair.Value)));
    }

    [Fact]
    public void NextOffersThePoolOnlyOfFreeTypesAndOnlyTheAssignedOfTheOthers()
    {
        var split = AssignmentModePolicy.SplitForNext(
            [WarehouseTaskType.Move, WarehouseTaskType.Count, WarehouseTaskType.Putaway],
            new Dictionary<WarehouseTaskType, TaskAssignmentMode>
            {
                [WarehouseTaskType.Count] = TaskAssignmentMode.Manual,
                [WarehouseTaskType.Putaway] = TaskAssignmentMode.Automatic,
                [WarehouseTaskType.Replenish] = TaskAssignmentMode.Manual,
            });

        Assert.Equal([WarehouseTaskType.Move], split.Pool);
        // Replenish no está entre los tipos de quien pide: no entra a ninguna lista.
        Assert.Equal([WarehouseTaskType.Count, WarehouseTaskType.Putaway], split.AssignedOnly);
    }

    [Fact]
    public void WithoutRowsNextBehavesAsToday()
    {
        var split = AssignmentModePolicy.SplitForNext(
            [WarehouseTaskType.Move, WarehouseTaskType.Count], new Dictionary<WarehouseTaskType, TaskAssignmentMode>());

        Assert.Equal([WarehouseTaskType.Move, WarehouseTaskType.Count], split.Pool);
        Assert.Empty(split.AssignedOnly);
    }

    // Revisión I-2 de R2: el push de la urgente libre sólo tiene sentido si el tipo se toma del pool.
    [Theory]
    [InlineData(null, true)]
    [InlineData(TaskAssignmentMode.Free, true)]
    [InlineData(TaskAssignmentMode.Manual, false)]
    [InlineData(TaskAssignmentMode.Automatic, false)]
    public void OnlyAFreeTypeIsTakenFromThePool(TaskAssignmentMode? configured, bool fromThePool) =>
        Assert.Equal(fromThePool, AssignmentModePolicy.IsTakenFromThePool(WarehouseTaskType.Count, configured));

    [Fact]
    public void ARowChangesOnlyWhenTheModeChanges()
    {
        var row = TaskAssignmentModeSetting.Create(Tenant, WarehouseTaskType.Putaway, TaskAssignmentMode.Manual);

        Assert.False(row.Set(TaskAssignmentMode.Manual));
        Assert.True(row.Set(TaskAssignmentMode.Automatic));
        Assert.Equal(TaskAssignmentMode.Automatic, row.Mode);
    }

    [Fact]
    public void ANewSettingsRowCarriesTheDefaultThresholds()
    {
        var settings = WmsSettings.Create(Tenant, Now);

        Assert.Equal(10, settings.SignalLostMinutes);
        Assert.Equal(30, settings.InactivityMinutes);
    }

    [Fact]
    public void ThresholdsChangeWithoutBumpingTheVersionUntilMarked()
    {
        var settings = WmsSettings.Create(Tenant, Now);

        Assert.False(settings.SetThresholds(10, 30));
        Assert.True(settings.SetThresholds(15, 30));
        Assert.Equal(1, settings.Version);

        settings.MarkChanged(Now.AddMinutes(1));
        Assert.Equal(2, settings.Version);
        Assert.Equal(Now.AddMinutes(1), settings.UpdatedAt);
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(61, 30)]
    [InlineData(10, 4)]
    [InlineData(10, 241)]
    public void ThresholdsOutOfRangeAreRejected(short signalLost, short inactivity)
    {
        var settings = WmsSettings.Create(Tenant, Now);

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetThresholds(signalLost, inactivity));
        Assert.Equal((10, 30), (settings.SignalLostMinutes, settings.InactivityMinutes));
    }

    [Theory]
    [InlineData(2, 5)]
    [InlineData(60, 240)]
    public void TheEdgesOfTheRangesAreAccepted(short signalLost, short inactivity) =>
        Assert.True(WmsSettings.Create(Tenant, Now).SetThresholds(signalLost, inactivity));
}
