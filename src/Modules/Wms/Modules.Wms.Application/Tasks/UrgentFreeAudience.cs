using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// D-12 del spec 2026-11-30 (resuelta por el owner el 2026-12-01: «la mejor práctica»): con el ajuste del tenant en
/// <c>WarehouseOperators</c>, el push de una tarea urgente que nadie tiene va a quien <b>puede actuar</b> sobre ella. En <c>Free</c>, los
/// que pueden hacerla (el permiso del tipo, como siempre); en <c>Manual</c>, los que pueden asignarla (<c>wms.task.manage</c>), porque
/// «Siguiente tarea» ya no se la ofrece a los operarios. <c>Automatic</c> se trata como <c>Manual</c> hasta que exista el motor (R4):
/// con el motor, la oferta al operario ya es el aviso. En los dos casos se cruza con <c>wms.document.read</c> y se deja fuera al actor.
/// </summary>
public static class UrgentFreeAudience
{
    public static string PermissionFor(WarehouseTaskType type, TaskAssignmentMode? configured) =>
        AssignmentModePolicy.IsTakenFromThePool(type, configured) ? TaskTypePermissions.For(type) : WmsPermissions.TaskManage;
}
