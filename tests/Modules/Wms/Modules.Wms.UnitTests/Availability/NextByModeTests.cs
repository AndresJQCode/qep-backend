using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §5.1 y §7.6 (R2): «Siguiente tarea» pide del pool sólo los tipos <c>Free</c>; los <c>Manual</c> y
/// <c>Automatic</c>, sólo si ya están asignados a quien pide. Mismo contrato, otro comportamiento.</summary>
public sealed class NextByModeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<NextTaskResultDto> NextAsync(TaskWorld world) =>
        new NextTaskHandler(
                world.Context(),
                world.Authorization,
                world.Warehouses(),
                world.Caller(),
                world.UnitOfWork(),
                world.Repository(),
                world.AssignmentModeRepository(),
                world.Clock(),
                world.Composer(),
                world.ClaimedNotifier(),
                new NextTaskValidator(),
                new AvailabilityWorld().Repository(),
                new WmsAvailabilityOptions())
            .HandleAsync(new NextTaskCommand(TaskWorld.Tenant, world.Warehouse.Id.Value, TaskWorld.Device), Ct);

    [Fact]
    public async Task FreeTypeBehavesAsToday()
    {
        var world = new TaskWorld();
        world.Permissions.Add(WmsPermissions.CountPerform);

        await NextAsync(world);

        var (pool, assignedOnly) = Assert.Single(world.CandidateRequests);
        // T8 (D-15): el CrossDock va con el permiso del muelle.
        Assert.Equal(
            [WarehouseTaskType.Move, WarehouseTaskType.Count, WarehouseTaskType.Putaway, WarehouseTaskType.Replenish, WarehouseTaskType.CrossDock], pool);
        Assert.Empty(assignedOnly);
    }

    [Fact]
    public async Task ManualAndAutomaticTypesAreNotOfferedFromThePool()
    {
        var world = new TaskWorld();
        world.Permissions.Add(WmsPermissions.CountPerform);
        world.AssignmentModes[WarehouseTaskType.Count] = TaskAssignmentMode.Manual;
        world.AssignmentModes[WarehouseTaskType.Putaway] = TaskAssignmentMode.Automatic;

        await NextAsync(world);

        var (pool, assignedOnly) = Assert.Single(world.CandidateRequests);
        Assert.Equal([WarehouseTaskType.Move, WarehouseTaskType.Replenish, WarehouseTaskType.CrossDock], pool);
        Assert.Equal([WarehouseTaskType.Count, WarehouseTaskType.Putaway], assignedOnly);
    }
}
