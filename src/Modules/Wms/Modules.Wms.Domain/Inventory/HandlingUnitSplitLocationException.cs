using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Inventory;

/// <summary>Spec T7 §5.3.3 y §6.4: el lote dejaría una placa con saldo en dos ubicaciones, o en una distinta de la suya
/// (<c>wms.handling_unit.split_location</c>, 422). <c>handlingUnitCode</c> viaja en las extensiones: la pantalla dice qué placa.</summary>
public sealed class HandlingUnitSplitLocationException(string handlingUnitCode)
    : DomainException(
        WmsErrorCodes.HandlingUnitSplitLocation,
        $"La placa {handlingUnitCode} quedaría en dos ubicaciones: muévela entera."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["handlingUnitCode"] = handlingUnitCode };
}
