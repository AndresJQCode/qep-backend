using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record GetSimulationDatasetsQuery(Guid TenantId, Guid WarehouseId) : IQuery<SimulationDatasetsDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/operating-profile/simulation-datasets</c> (spec 2026-12-07 de la simulación §2.9): cuántos pedidos
/// trae cada conjunto, para que la pantalla los muestre antes de simular. Orden: permiso → bodega del tenant (403) → zona efectiva (la de
/// simular) → día pico con la misma lectura que simular, así los dos coinciden → una sola cuenta por día sobre esos 30 días, que
/// contienen a los otros dos conjuntos. Una bodega sin historial responde ceros, nunca un error. No escribe.
/// </summary>
public sealed class GetSimulationDatasetsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseShiftScheduleRepository schedules,
    ITenantClock tenantClock,
    IWarehouseIntelligenceReader history,
    IClock clock)
    : IQueryHandler<GetSimulationDatasetsQuery, SimulationDatasetsDto>
{
    public async Task<SimulationDatasetsDto> HandleAsync(GetSimulationDatasetsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var schedule = await schedules.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, query.TenantId, schedule, cancellationToken);
        var now = clock.UtcNow;
        var search = SimulationDatasets.PeakSearch(now, zone);
        var peak = await history.FindPeakDayAsync(
            query.TenantId, query.WarehouseId, search.From, search.To, zone.Id, cancellationToken);
        var byDay = (await history.CountOrdersByDayAsync(
                query.TenantId, query.WarehouseId, search.From, search.To, zone.Id, cancellationToken))
            .ToDictionary(item => item.Day, item => item.Orders);

        return new SimulationDatasetsDto(
        [
            .. OperatingProfileCatalog.SimulationDatasets.Select(key =>
            {
                var windows = SimulationDatasets.Resolve(Enum.Parse<SimulationDataset>(key), now, zone, peak);
                var (ordersPerDay, days) = SimulationDatasets.Summarize(windows, byDay);
                return new SimulationDatasetDto(key, OperatingProfileCatalogTexts.SimulationDatasets[key], ordersPerDay, days);
            }),
        ]);
    }
}
