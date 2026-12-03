using BuildingBlocks.Application;

namespace Modules.Wms.Application;

/// <summary><c>GET /warehouses/{warehouseId}/productivity</c> (spec de productividad del supervisor §6.1).</summary>
public sealed record GetWarehouseProductivityQuery(Guid TenantId, Guid WarehouseId, TeamProductivityPeriodInput Period)
    : IQuery<WarehouseProductivityDto>;

/// <summary><c>GET /warehouses/{warehouseId}/productivity/{memberId}</c> (§6.2).</summary>
public sealed record GetOperatorProductivityQuery(Guid TenantId, Guid WarehouseId, Guid MemberId, TeamProductivityPeriodInput Period)
    : IQuery<OperatorProductivityDto>;
