using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record DiagnoseOperatingProfileQuery(Guid TenantId, Guid WarehouseId, OperatingProfileSettingsRequest? Profile)
    : IQuery<OperatingProfileDiagnosisDto>;

/// <summary>
/// <c>POST /warehouses/{warehouseId}/operating-profile/diagnosis</c> (spec 2026-12-07 §3.1). Es un <c>POST</c> porque lleva el borrador
/// en el cuerpo, pero es una consulta: nunca guarda ni audita. Orden: permiso → bodega del tenant (403, nunca 404) → el borrador, con los
/// mismos 422 que guardar → diagnóstico.
/// </summary>
public sealed class DiagnoseOperatingProfileHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    OperatingProfileDraftValidator drafts,
    OperatingProfileDiagnostician diagnostician)
    : IQueryHandler<DiagnoseOperatingProfileQuery, OperatingProfileDiagnosisDto>
{
    public async Task<OperatingProfileDiagnosisDto> HandleAsync(
        DiagnoseOperatingProfileQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        // Con el árbol de ubicaciones: lo usan las referencias del perfil y el plano.
        var warehouse = await warehouses.GetAsync(query.TenantId, new WarehouseId(query.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var settings = await drafts.ValidateAsync(query.TenantId, warehouse, query.Profile, cancellationToken);
        var outcome = await diagnostician.DiagnoseAsync(query.TenantId, warehouse, settings, cancellationToken);

        return OperatingProfileDiagnosisDto.Of(outcome.Findings);
    }
}
