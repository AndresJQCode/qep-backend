using BuildingBlocks.Domain;
using Modules.Wms.Domain;

namespace Modules.Wms.Application;

/// <summary>422 <c>wms.task.handling_unit_has_open_task</c> (spec T4b §5.7): la placa ya tiene un <c>Putaway</c> de placa abierto; <c>taskId</c>
/// dice cuál, para que la pantalla lleve al supervisor a esa tarea sin otra consulta.</summary>
public sealed class HandlingUnitHasOpenTaskException(Guid taskId)
    : DomainException(WmsErrorCodes.TaskHandlingUnitHasOpenTask, "Esta placa ya tiene una tarea de almacenamiento abierta."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?> { ["taskId"] = taskId };
}
