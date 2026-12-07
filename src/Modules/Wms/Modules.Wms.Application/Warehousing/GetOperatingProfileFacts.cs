using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetOperatingProfileFactsQuery(Guid TenantId, Guid WarehouseId) : IQuery<OperatingProfileFactsDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/operating-profile/facts</c> (spec 2026-12-07 §7): lo que QEP calcula del historial de los últimos
/// 90 días. Orden: permiso → bodega del tenant (403) → ventana deslizante en UTC → muestra del lector → cálculo puro. Una bodega sin
/// historial responde los datos en <c>null</c> con <c>sampleSize: 0</c>, no un error. No escribe.
/// </summary>
public sealed class GetOperatingProfileFactsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IOperatingProfileFactsReader reader,
    IClock clock)
    : IQueryHandler<GetOperatingProfileFactsQuery, OperatingProfileFactsDto>
{
    public async Task<OperatingProfileFactsDto> HandleAsync(GetOperatingProfileFactsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var to = clock.UtcNow;
        var from = to.AddDays(-OperatingProfileFactsCalculator.WindowDays);
        var sample = await reader.ReadAsync(query.TenantId, query.WarehouseId, from, to, cancellationToken);
        return OperatingProfileFactsCalculator.Calculate(sample, from, to);
    }
}
