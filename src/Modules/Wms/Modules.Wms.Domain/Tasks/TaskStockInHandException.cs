using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Tasks;

/// <summary>Spec T6 §5.3 y §6.4: soltar, retener, desasignar o cancelar una tarea (o la línea) con mercancía en <c>HANDLING</c>
/// (<c>wms.task.stock_in_hand</c>, 422). <c>quantityInHand</c> viaja en las extensiones: la pantalla dice cuánto hay que entregar antes.</summary>
public sealed class TaskStockInHandException(decimal quantityInHand)
    : DomainException(WmsErrorCodes.TaskStockInHand, "Tienes mercancía en la mano: entrégala antes de soltar, retener o cancelar la tarea."),
      IHasProblemExtensions
{
    public decimal QuantityInHand { get; } = quantityInHand;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["quantityInHand"] = quantityInHand };
}
