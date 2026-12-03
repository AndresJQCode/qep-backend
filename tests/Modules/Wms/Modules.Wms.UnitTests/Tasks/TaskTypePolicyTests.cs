using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

public sealed class TaskTypePolicyTests
{
    public static TheoryData<WarehouseTaskType> EveryType() => [.. Enum.GetValues<WarehouseTaskType>()];

    [Fact]
    public void ACountLastsThirtyMinutesHasPriorityThreeAndNoDestinationOverride()
    {
        Assert.Equal(3, TaskTypePolicy.DefaultPriority(WarehouseTaskType.Count));
        Assert.Equal(TimeSpan.FromMinutes(30), TaskTypePolicy.LeaseDuration(WarehouseTaskType.Count));
        Assert.False(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.Count));
    }

    [Fact]
    public void ACountHasNoMovementReason()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Count));
    }

    [Fact]
    public void OnlyACountConfirmsByCount()
    {
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Move));
        Assert.True(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Count));
        Assert.Throws<ArgumentOutOfRangeException>(() => TaskTypePolicy.ConfirmsByCount((WarehouseTaskType)99));
    }

    [Theory]
    [MemberData(nameof(EveryType))]
    public void EveryTypeIsCoveredByEveryPolicy(WarehouseTaskType type)
    {
        _ = TaskTypePolicy.DefaultPriority(type);
        _ = TaskTypePolicy.LeaseDuration(type);
        _ = TaskTypePolicy.AllowsDestinationOverride(type);
        _ = TaskTypePolicy.ConfirmsByCount(type);
        _ = TaskTypePolicy.DestinationStatus(type, StockStatus.Received);
        _ = TaskTypePolicy.CanHaveDependents(type);
        _ = TaskTypePolicy.IsTwoStep(type);
        _ = TaskTypePermissions.For(type);
        _ = AssignmentModePolicy.Default(type);
        _ = AssignmentRules.For(type);
        if (!TaskTypePolicy.ConfirmsByCount(type))
        {
            Assert.IsType<MovementReason>(TaskTypePolicy.MovementReasonOf(type));
        }
    }

    // Spec T7 §5.4: el Pack verifica y empaca en placas, un paso, sin destino distinto del planeado y sin dependientes.
    [Fact]
    public void PackPolicyCoversEveryMethod()
    {
        Assert.Equal(5, TaskTypePolicy.DefaultPriority(WarehouseTaskType.Pack));
        Assert.Equal(TimeSpan.FromMinutes(30), TaskTypePolicy.LeaseDuration(WarehouseTaskType.Pack));
        Assert.False(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.Pack));
        Assert.Equal(MovementReason.Pack, TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Pack));
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Pack));
        Assert.Equal(StockStatus.Available, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Pack, StockStatus.Available));
        Assert.False(TaskTypePolicy.CanHaveDependents(WarehouseTaskType.Pack));
        Assert.False(TaskTypePolicy.IsTwoStep(WarehouseTaskType.Pack));
        Assert.Equal(WmsPermissions.PackPerform, TaskTypePermissions.For(WarehouseTaskType.Pack));
        Assert.Equal(TaskAssignmentMode.Free, AssignmentModePolicy.Default(WarehouseTaskType.Pack));
        Assert.Same(AssignmentRules.For(WarehouseTaskType.Move), AssignmentRules.For(WarehouseTaskType.Pack));
    }

    // Spec T7 §5.4 y §5.7: el Stage lleva placas al carril, un paso; el carril se escoge al confirmar y no es un «override».
    [Fact]
    public void StagePolicyCoversEveryMethod()
    {
        Assert.Equal(6, TaskTypePolicy.DefaultPriority(WarehouseTaskType.Stage));
        Assert.Equal(TimeSpan.FromMinutes(15), TaskTypePolicy.LeaseDuration(WarehouseTaskType.Stage));
        Assert.False(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.Stage));
        Assert.Equal(MovementReason.Stage, TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Stage));
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Stage));
        Assert.Equal(StockStatus.Available, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Stage, StockStatus.Available));
        Assert.False(TaskTypePolicy.CanHaveDependents(WarehouseTaskType.Stage));
        Assert.False(TaskTypePolicy.IsTwoStep(WarehouseTaskType.Stage));
        Assert.Equal(WmsPermissions.PackPerform, TaskTypePermissions.For(WarehouseTaskType.Stage));
        Assert.Equal(TaskAssignmentMode.Free, AssignmentModePolicy.Default(WarehouseTaskType.Stage));
        Assert.Same(AssignmentRules.For(WarehouseTaskType.Move), AssignmentRules.For(WarehouseTaskType.Stage));
    }

    // Spec T7 §5.4 y §5.10 (D-19): la Exchange corrige un pick, un paso por línea, con el permiso del picking; lo devuelto a una ubicación de
    // cuarentena queda en cuarentena.
    [Fact]
    public void ExchangePolicyCoversEveryMethod()
    {
        Assert.Equal(7, TaskTypePolicy.DefaultPriority(WarehouseTaskType.Exchange));
        Assert.Equal(TimeSpan.FromMinutes(15), TaskTypePolicy.LeaseDuration(WarehouseTaskType.Exchange));
        Assert.False(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.Exchange));
        Assert.Equal(MovementReason.InternalMove, TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Exchange));
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Exchange));
        Assert.Equal(StockStatus.Available, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Exchange, StockStatus.Available));
        Assert.Equal(
            StockStatus.Quarantine,
            TaskTypePolicy.DestinationStatus(WarehouseTaskType.Exchange, StockStatus.Available, LocationRole.Quarantine));
        Assert.Equal(
            StockStatus.Available,
            TaskTypePolicy.DestinationStatus(WarehouseTaskType.Move, StockStatus.Available, LocationRole.Quarantine));
        Assert.False(TaskTypePolicy.CanHaveDependents(WarehouseTaskType.Exchange));
        Assert.False(TaskTypePolicy.IsTwoStep(WarehouseTaskType.Exchange));
        Assert.Equal(WmsPermissions.PickPerform, TaskTypePermissions.For(WarehouseTaskType.Exchange));
        Assert.Equal(TaskAssignmentMode.Free, AssignmentModePolicy.Default(WarehouseTaskType.Exchange));
        Assert.Same(AssignmentRules.For(WarehouseTaskType.Move), AssignmentRules.For(WarehouseTaskType.Exchange));
    }

    // Spec T8 §5.4: el CrossDock lleva lo cruzado del muelle a empaque con su asignación, un paso, sin destino libre, con el permiso del
    // operario del muelle (D-15) y la prioridad de DA-10 (Stage 6 → CrossDock 6 → Putaway 5).
    [Fact]
    public void CrossDockPolicyCoversEveryMethod()
    {
        Assert.Equal(6, TaskTypePolicy.DefaultPriority(WarehouseTaskType.CrossDock));
        Assert.Equal(TimeSpan.FromMinutes(15), TaskTypePolicy.LeaseDuration(WarehouseTaskType.CrossDock));
        Assert.False(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.CrossDock));
        Assert.Equal(MovementReason.CrossDock, TaskTypePolicy.MovementReasonOf(WarehouseTaskType.CrossDock));
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.CrossDock));
        Assert.Equal(StockStatus.Available, TaskTypePolicy.DestinationStatus(WarehouseTaskType.CrossDock, StockStatus.Available));
        Assert.Equal(
            StockStatus.Available,
            TaskTypePolicy.DestinationStatus(WarehouseTaskType.CrossDock, StockStatus.Available, LocationRole.Packing));
        Assert.False(TaskTypePolicy.CanHaveDependents(WarehouseTaskType.CrossDock));
        Assert.False(TaskTypePolicy.IsTwoStep(WarehouseTaskType.CrossDock));
        Assert.Equal(WmsPermissions.PutawayPerform, TaskTypePermissions.For(WarehouseTaskType.CrossDock));
        Assert.Equal(TaskAssignmentMode.Free, AssignmentModePolicy.Default(WarehouseTaskType.CrossDock));
        Assert.Same(AssignmentRules.For(WarehouseTaskType.Move), AssignmentRules.For(WarehouseTaskType.CrossDock));
    }

    [Fact]
    public void PutawayDefaultsAreSpecified()
    {
        Assert.Equal(5, TaskTypePolicy.DefaultPriority(WarehouseTaskType.Putaway));
        Assert.Equal(TimeSpan.FromMinutes(15), TaskTypePolicy.LeaseDuration(WarehouseTaskType.Putaway));
        Assert.True(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.Putaway));
        Assert.Equal(MovementReason.Putaway, TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Putaway));
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Putaway));
        Assert.Equal(WmsPermissions.PutawayPerform, TaskTypePermissions.For(WarehouseTaskType.Putaway));
    }

    [Fact]
    public void ReplenishPolicyCoversEveryMethod()
    {
        Assert.Equal(8, TaskTypePolicy.DefaultPriority(WarehouseTaskType.Replenish));
        Assert.Equal(TimeSpan.FromMinutes(15), TaskTypePolicy.LeaseDuration(WarehouseTaskType.Replenish));
        // El destino lo fija la estrategia al planear: el operario no lo cambia.
        Assert.False(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.Replenish));
        Assert.Equal(MovementReason.Replenish, TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Replenish));
        // Se cierra con confirmar y faltante, como un movimiento.
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Replenish));
        // Lo repuesto llega a picking disponible, con el estado con que salió de la reserva.
        Assert.Equal(StockStatus.Available, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Replenish, StockStatus.Available));
        Assert.Equal(WmsPermissions.PutawayPerform, TaskTypePermissions.For(WarehouseTaskType.Replenish));
        Assert.True(TaskTypePolicy.CanHaveDependents(WarehouseTaskType.Replenish));
    }

    // T6 §5.3: el picking de dos pasos. El destino se escoge al entregar entre estaciones de empaque (no es un «override»), la
    // asignación viaja Available → Available y su dependiente real (el Pack) llega en T7.
    [Fact]
    public void PickPolicyCoversEveryMethod()
    {
        Assert.Equal(7, TaskTypePolicy.DefaultPriority(WarehouseTaskType.Pick));
        Assert.Equal(TimeSpan.FromMinutes(15), TaskTypePolicy.LeaseDuration(WarehouseTaskType.Pick));
        Assert.False(TaskTypePolicy.AllowsDestinationOverride(WarehouseTaskType.Pick));
        Assert.Equal(MovementReason.Pick, TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Pick));
        Assert.False(TaskTypePolicy.ConfirmsByCount(WarehouseTaskType.Pick));
        Assert.Equal(StockStatus.Available, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Pick, StockStatus.Available));
        Assert.False(TaskTypePolicy.CanHaveDependents(WarehouseTaskType.Pick));
        Assert.True(TaskTypePolicy.IsTwoStep(WarehouseTaskType.Pick));
        Assert.Equal(WmsPermissions.PickPerform, TaskTypePermissions.For(WarehouseTaskType.Pick));
        Assert.Equal(TaskAssignmentMode.Free, AssignmentModePolicy.Default(WarehouseTaskType.Pick));
        Assert.NotNull(AssignmentRules.For(WarehouseTaskType.Pick));
    }

    [Fact]
    public void OnlyPickIsTwoStep()
    {
        foreach (var type in Enum.GetValues<WarehouseTaskType>())
        {
            Assert.Equal(type == WarehouseTaskType.Pick, TaskTypePolicy.IsTwoStep(type));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => TaskTypePolicy.IsTwoStep((WarehouseTaskType)99));
    }

    [Fact]
    public void OnlyAReplenishCanHaveDependentsToday()
    {
        foreach (var type in Enum.GetValues<WarehouseTaskType>())
        {
            Assert.Equal(type == WarehouseTaskType.Replenish, TaskTypePolicy.CanHaveDependents(type));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => TaskTypePolicy.CanHaveDependents((WarehouseTaskType)99));
    }

    [Fact]
    public void OnlyPutawayChangesTheStatusAtTheDestination()
    {
        Assert.Equal(StockStatus.Available, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Putaway, StockStatus.Received));
        Assert.Equal(StockStatus.Received, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Move, StockStatus.Received));
        Assert.Equal(StockStatus.Quarantine, TaskTypePolicy.DestinationStatus(WarehouseTaskType.Move, StockStatus.Quarantine));
        Assert.Throws<ArgumentOutOfRangeException>(() => TaskTypePolicy.DestinationStatus((WarehouseTaskType)99, StockStatus.Received));
    }

    [Fact]
    public void EveryTaskTypeHasAPolicyEntry()
    {
        foreach (var type in Enum.GetValues<WarehouseTaskType>())
        {
            _ = TaskTypePolicy.DefaultPriority(type);
            _ = TaskTypePolicy.LeaseDuration(type);
            _ = TaskTypePolicy.AllowsDestinationOverride(type);
            _ = TaskTypePolicy.ConfirmsByCount(type);
            _ = TaskTypePolicy.DestinationStatus(type, StockStatus.Received);
            _ = TaskTypePermissions.For(type);
            if (!TaskTypePolicy.ConfirmsByCount(type))
            {
                _ = TaskTypePolicy.MovementReasonOf(type);
            }
        }
    }

    [Fact]
    public void ACountNeedsTheCountPerformPermission()
    {
        Assert.Equal(WmsPermissions.CountPerform, TaskTypePermissions.For(WarehouseTaskType.Count));
    }

    [Fact]
    public void WithOnlyCountPerformTheCallerMayExecuteOnlyCounts()
    {
        var world = new TaskWorld();
        world.Permissions.Clear();
        world.Permissions.Add(WmsPermissions.CountPerform);

        Assert.Equal([WarehouseTaskType.Count], TaskTypePermissions.AllowedFor(world.Context()));
    }
}
