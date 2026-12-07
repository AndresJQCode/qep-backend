using BuildingBlocks.Application;

namespace Modules.Wms.Application;

/// <summary>
/// <c>POST /warehouses/{warehouseId}/operating-profile/versions</c> (spec 2026-12-07 §3.4). Aplanado (S25): la clave del mapa
/// <c>errors</c> es <c>profile.…</c> y no <c>request.profile.…</c>. El perfil llega sin validar: lo revisa
/// <see cref="OperatingProfileValidator"/> y, si falla, el handler lanza <c>WmsDomainException</c> con el mapa por campo.
/// </summary>
public sealed record SaveOperatingProfileVersionCommand(
    Guid TenantId,
    Guid WarehouseId,
    OperatingProfileSettingsRequest? Profile,
    bool Activate) : ICommand<OperatingProfileDto>
{
    public static SaveOperatingProfileVersionCommand From(Guid tenantId, Guid warehouseId, SaveOperatingProfileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, warehouseId, request.Profile, request.Activate);
    }
}
