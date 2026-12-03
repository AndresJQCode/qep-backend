namespace Modules.Wms.Domain.Tasks;

/// <summary>
/// Lo que el estado de una tarea deja hacer al supervisor (<see cref="WarehouseTask.AllowedActions"/>). El orden de los miembros es el
/// del contrato, y la pantalla pinta los botones en ese orden. Las acciones del operario (reclamar, confirmar…) no entran: dependen del
/// lease y del permiso del tipo, no del supervisor.
/// </summary>
public enum TaskAction
{
    Publish,
    Hold,
    Assign,
    Unassign,
    ChangePriority,
    Cancel,
    CancelLine,
}
