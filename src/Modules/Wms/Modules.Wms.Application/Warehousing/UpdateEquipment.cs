using BuildingBlocks.Application;

namespace Modules.Wms.Application;

/// <summary>Aplanado como <see cref="CreateEquipmentCommand"/> (S25). La bodega viene de la ruta y no se puede cambiar (S-17).</summary>
public sealed record UpdateEquipmentCommand(
    Guid TenantId,
    Guid WarehouseId,
    Guid EquipmentId,
    string Code,
    string Name,
    Guid TypeId,
    int Quantity,
    decimal? MaxWeightKg,
    decimal? MaxVolumeL,
    decimal? LengthCm,
    decimal? WidthCm,
    decimal? HeightCm,
    int? Compartments,
    IReadOnlyList<string>? Restrictions,
    IReadOnlyList<string>? PickingModes,
    string Status,
    EquipmentBasePositionDto? BasePosition,
    long Version) : ICommand<EquipmentDto>, IEquipmentFields
{
    public static UpdateEquipmentCommand From(Guid tenantId, Guid warehouseId, Guid equipmentId, UpdateEquipmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId, warehouseId, equipmentId, request.Code ?? string.Empty, request.Name ?? string.Empty, request.TypeId, request.Quantity,
            request.MaxWeightKg, request.MaxVolumeL, request.LengthCm, request.WidthCm, request.HeightCm, request.Compartments,
            request.Restrictions, request.PickingModes, request.Status ?? string.Empty, request.BasePosition, request.Version);
    }
}

public sealed class UpdateEquipmentValidator : EquipmentFieldsValidator<UpdateEquipmentCommand>;
