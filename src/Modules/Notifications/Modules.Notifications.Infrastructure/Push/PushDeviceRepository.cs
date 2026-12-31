using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;
using Npgsql;

namespace Modules.Notifications.Infrastructure.Push;

/// <summary>
/// Spec 2026-11-28 §4.5. Raw SQL on purpose: the upsert on <c>installation_id</c> is the only way to guarantee one row per installation
/// under concurrent registrations. The token is a credential and is never logged: only ids.
/// </summary>
internal sealed partial class PushDeviceRepository(NotificationsDbContext dbContext, ILogger<PushDeviceRepository> logger) : IPushDeviceRepository
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Push device {InstallationId} registered for member {MemberId} of tenant {TenantId}.")]
    private static partial void LogRegistered(ILogger logger, Guid installationId, Guid memberId, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Push device {InstallationId} of member {MemberId} unregistered.")]
    private static partial void LogUnregistered(ILogger logger, Guid installationId, Guid memberId);

    internal const string TokenIndex = "UX_push_devices_token";

    [LoggerMessage(Level = LogLevel.Information, Message = "Push device {InstallationId} lost a token race against another registration; the other one stays.")]
    private static partial void LogTokenRaceLost(ILogger logger, Guid installationId);

    /// <summary>Two registrations of the same token on different installations can both pass the <c>DELETE</c> and then collide on the
    /// token index. By index name, not by the bare 23505: the installation index is handled by the upsert itself.</summary>
    internal static bool IsTokenCollision(Exception exception) =>
        (exception as PostgresException ?? exception.InnerException as PostgresException) is
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: TokenIndex };

    public async Task UpsertAsync(
        Guid tenantId,
        Guid memberId,
        Guid installationId,
        string platform,
        string token,
        Guid? sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            await UpsertOnceAsync(tenantId, memberId, installationId, platform, token, sessionId, now, cancellationToken);
        }
        catch (Exception exception) when (IsTokenCollision(exception))
        {
            // The other registration committed first: its DELETE now sees it, so one retry settles it.
            try
            {
                await UpsertOnceAsync(tenantId, memberId, installationId, platform, token, sessionId, now, cancellationToken);
            }
            catch (Exception second) when (IsTokenCollision(second))
            {
                // Still colliding: whoever holds the token keeps it (the last to commit wins) and this call is not an error.
                LogTokenRaceLost(logger, installationId);
            }
        }
    }

    private async Task UpsertOnceAsync(
        Guid tenantId,
        Guid memberId,
        Guid installationId,
        string platform,
        string token,
        Guid? sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var universalNow = now.ToUniversalTime();
        var id = Guid.CreateVersion7();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // A token lives in one installation: the previous holder (the app was reinstalled, or the token was handed over) loses it.
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.push_devices WHERE token = {token} AND installation_id <> {installationId}",
            cancellationToken);

        // One row per installation: another membership's row is moved, and registered_at restarts only when the owner changed.
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO notifications.push_devices
                (id, tenant_id, member_id, installation_id, platform, token, session_id, registered_at, renewed_at)
            VALUES ({id}, {tenantId}, {memberId}, {installationId}, {platform}, {token}, {sessionId}, {universalNow}, {universalNow})
            ON CONFLICT (installation_id) DO UPDATE SET
                registered_at = CASE
                    WHEN push_devices.tenant_id = EXCLUDED.tenant_id AND push_devices.member_id = EXCLUDED.member_id
                        THEN push_devices.registered_at
                    ELSE EXCLUDED.registered_at END,
                tenant_id = EXCLUDED.tenant_id,
                member_id = EXCLUDED.member_id,
                platform = EXCLUDED.platform,
                token = EXCLUDED.token,
                session_id = EXCLUDED.session_id,
                renewed_at = EXCLUDED.renewed_at
            """,
            cancellationToken);

        // The cap: the newest ones stay (the one just written is the newest), the rest of the membership goes.
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM notifications.push_devices
            WHERE id IN (
                SELECT id FROM notifications.push_devices
                WHERE tenant_id = {tenantId} AND member_id = {memberId}
                ORDER BY renewed_at DESC, id DESC
                OFFSET {PushDevice.MaxPerMember})
            """,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        LogRegistered(logger, installationId, memberId, tenantId);
    }

    public async Task<int> DeleteAsync(Guid tenantId, Guid memberId, Guid installationId, CancellationToken cancellationToken)
    {
        var deleted = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM notifications.push_devices WHERE installation_id = {installationId} AND tenant_id = {tenantId} AND member_id = {memberId}",
            cancellationToken);
        if (deleted > 0)
        {
            LogUnregistered(logger, installationId, memberId);
        }

        return deleted;
    }
}
