using BuildingBlocks.Application;

namespace Modules.Wms.Application;

/// <summary>Aplanado (S25): la clave del mapa <c>errors</c> es <c>Code</c> y no <c>Request.Code</c>.</summary>
public sealed record CreateEquipmentCommand(
    Guid TenantId,
    Guid WarehouseId,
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
    EquipmentBasePositionDto? BasePosition) : ICommand<EquipmentDto>, IEquipmentFields
{
    public static CreateEquipmentCommand From(Guid tenantId, Guid warehouseId, CreateEquipmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Un texto ausente llega null aunque el record lo declare no nulo: se vuelve vacío para que lo atrape el validador.
        return new(
            tenantId, warehouseId, request.Code ?? string.Empty, request.Name ?? string.Empty, request.TypeId, request.Quantity,
            request.MaxWeightKg, request.MaxVolumeL, request.LengthCm, request.WidthCm, request.HeightCm, request.Compartments,
            request.Restrictions, request.PickingModes, request.Status ?? string.Empty, request.BasePosition);
    }
}

public sealed class CreateEquipmentValidator : EquipmentFieldsValidator<CreateEquipmentCommand>;
