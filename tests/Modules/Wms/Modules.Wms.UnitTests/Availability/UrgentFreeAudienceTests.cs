using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>D-12 (resuelta por el owner, 2026-12-01): a quién avisa el push de una urgente libre según el modo de su tipo. En <c>Free</c>,
/// a quien puede hacerla (los operarios, como siempre); en <c>Manual</c>, y en <c>Automatic</c> mientras no exista el motor, a quien puede
/// asignarla (<c>wms.task.manage</c>), porque los operarios ya no la pueden pedir.</summary>
public sealed class UrgentFreeAudienceTests
{
    [Theory]
    [InlineData(WarehouseTaskType.Move, WmsPermissions.PutawayPerform)]
    [InlineData(WarehouseTaskType.Count, WmsPermissions.CountPerform)]
    public void AFreeTypeTellsWhoCanPerformIt(WarehouseTaskType type, string permission)
    {
        Assert.Equal(permission, UrgentFreeAudience.PermissionFor(type, null));
        Assert.Equal(permission, UrgentFreeAudience.PermissionFor(type, TaskAssignmentMode.Free));
    }

    [Theory]
    [InlineData(TaskAssignmentMode.Manual)]
    [InlineData(TaskAssignmentMode.Automatic)]
    public void AManualOrAutomaticTypeTellsWhoCanAssignIt(TaskAssignmentMode mode) =>
        Assert.Equal(WmsPermissions.TaskManage, UrgentFreeAudience.PermissionFor(WarehouseTaskType.Count, mode));
}
