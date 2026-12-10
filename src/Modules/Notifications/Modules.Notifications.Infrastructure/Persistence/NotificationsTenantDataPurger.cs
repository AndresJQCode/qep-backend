using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Notifications.Infrastructure.Persistence;

/// <summary>Spec 2026-12-08: los avisos de la empresa, enviados o por enviar, y sus dispositivos. Lo que cuelga de
/// <c>in_app_notifications</c> va antes para que el conteo no dependa de la cascada.</summary>
internal sealed class NotificationsTenantDataPurger(NotificationsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "notifications";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("notifications", "notifications"),
        new("notifications", "in_app_notifications"),
        new("notifications", "push_deliveries"),
        new("notifications", "push_devices"),
        new("notifications", "task_notice_escalations"),
        new("notifications", "hr_birthday_deliveries"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.push_deliveries WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.task_notice_escalations WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.in_app_notifications WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.push_devices WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.hr_birthday_deliveries WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.notifications WHERE tenant_id = {tenantId}", cancellationToken);
}
