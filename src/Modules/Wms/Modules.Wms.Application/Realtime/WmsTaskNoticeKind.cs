namespace Modules.Wms.Application;

/// <summary>Spec 2026-11-28 §4.2 y §4.4: el aviso de campana de una tarea. Es el <c>kind</c> de <c>wms.task.notice.v1</c>, por nombre;
/// Notifications lo traduce a su <c>WmsTaskAssigned</c>, <c>WmsTaskUnassigned</c> o <c>WmsTaskUrgent</c>.</summary>
public enum WmsTaskNoticeKind
{
    Assigned,
    Unassigned,
    Urgent,
}
