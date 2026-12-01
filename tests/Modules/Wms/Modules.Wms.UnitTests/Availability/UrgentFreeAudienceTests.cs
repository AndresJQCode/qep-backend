using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>D-12 (resuelta por el owner, 2026-12-01; ajustada en R4 con el motor): a quién avisa el push de una urgente libre según el modo de
/// su tipo. En <c>Free</c>, a quien puede hacerla (los operarios, como siempre); en <c>Manual</c>, a quien puede asignarla
/// (<c>wms.task.manage</c>), porque los operarios ya no la pueden pedir; en <c>Automatic</c>, a nadie: el motor se la ofrece a un operario y
/// esa oferta ya es el aviso.</summary>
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

    [Fact]
    public void AManualTypeTellsWhoCanAssignIt() =>
        Assert.Equal(WmsPermissions.TaskManage, UrgentFreeAudience.PermissionFor(WarehouseTaskType.Count, TaskAssignmentMode.Manual));

    [Fact]
    public void AnAutomaticTypeTellsNobodyBecauseTheEngineOffersIt() =>
        Assert.Null(UrgentFreeAudience.PermissionFor(WarehouseTaskType.Count, TaskAssignmentMode.Automatic));
}
