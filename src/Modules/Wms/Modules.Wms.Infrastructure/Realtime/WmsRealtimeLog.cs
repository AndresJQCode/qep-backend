using Microsoft.Extensions.Logging;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>Un fallo al publicar en vivo nunca rompe la acción del operario; queda en el log sólo con ids (spec 2026-11-28 §2).</summary>
internal static partial class WmsRealtimeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms task notice for tenant {TenantId} member {MemberId} task {TaskId} was not published.")]
    public static partial void MemberNoticeFailed(ILogger logger, Guid tenantId, Guid memberId, Guid taskId, Exception exception);
}
