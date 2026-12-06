using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Inventory;

/// <summary>
/// Spec serie D-6: un 422 de serie (<c>wms.serial.*</c>, <c>wms.receipt.serial_duplicate</c>) con la extensión <c>serials</c>: los textos que
/// fallaron. Con 20 escaneos, la app marca cuál sobra sin leer el mensaje (precedente: <c>quantityInHand</c> de
/// <see cref="Tasks.TaskStockInHandException"/>).
/// </summary>
public sealed class SerialException(string code, string message, IReadOnlyList<string> serials)
    : DomainException(code, message), IHasProblemExtensions
{
    public IReadOnlyList<string> Serials { get; } = serials;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["serials"] = serials };
}
