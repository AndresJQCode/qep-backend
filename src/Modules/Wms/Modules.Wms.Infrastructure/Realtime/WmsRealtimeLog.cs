using Microsoft.Extensions.Logging;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>Un fallo al publicar en vivo nunca rompe la acción del operario; queda en el log sólo con ids (spec 2026-11-28 §2).</summary>
internal static partial class WmsRealtimeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms task notice for tenant {TenantId} member {MemberId} task {TaskId} was not published.")]
    public static partial void MemberNoticeFailed(ILogger logger, Guid tenantId, Guid memberId, Guid taskId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms free urgent task {TaskId} of tenant {TenantId}: the operators could not be resolved, so no push goes out.")]
    public static partial void UrgentFreeRecipientsFailed(ILogger logger, Guid tenantId, Guid taskId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms free urgent task {TaskId} of tenant {TenantId}: {Count} operators, only the first {Cap} get the push.")]
    public static partial void UrgentFreeRecipientsCapped(ILogger logger, Guid tenantId, Guid taskId, int count, int cap);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms availability notice for tenant {TenantId} member {MemberId} was not published.")]
    public static partial void AvailabilityNoticeFailed(ILogger logger, Guid tenantId, Guid memberId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms operators board notice for tenant {TenantId} warehouse {WarehouseId} was not published.")]
    public static partial void OperatorsBoardNoticeFailed(ILogger logger, Guid tenantId, Guid warehouseId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms stock moved notice for tenant {TenantId} warehouse {WarehouseId} movement {MovementId} was not published.")]
    public static partial void StockMovedNoticeFailed(ILogger logger, Guid tenantId, Guid warehouseId, Guid movementId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms stock moved notices of tenant {TenantId} warehouse {WarehouseId}: {Total} routes in one commit, only the first {Cap} are noticed.")]
    public static partial void StockMovedCapped(ILogger logger, Guid tenantId, Guid warehouseId, int total, int cap);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms operators board of tenant {TenantId}: the shift warehouses could not be read; only the task warehouse is noticed.")]
    public static partial void ShiftBoardsUnresolved(ILogger logger, Guid tenantId, Exception exception);
}
