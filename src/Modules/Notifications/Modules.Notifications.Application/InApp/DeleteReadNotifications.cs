using BuildingBlocks.Application;
using BuildingBlocks.Application.Realtime;
using Modules.Tenancy.Application;

namespace Modules.Notifications.Application;

public sealed record DeleteReadNotificationsCommand(Guid TenantId) : ICommand<DeleteReadResultDto>;

/// <summary>
/// Spec 2026-12-14: "delete read" of the bell. The caller's read entries are dismissed, not deleted, so a republished event still hits
/// the row by its dedupe key and does not bring the entry back; retention removes them like any other.
/// </summary>
public sealed class DeleteReadNotificationsHandler(
    IExecutionContext executionContext,
    IMembershipDirectory memberships,
    IInAppNotificationRepository repository,
    IRealtimeMemberPublisher publisher,
    IClock clock)
    : ICommandHandler<DeleteReadNotificationsCommand, DeleteReadResultDto>
{
    public async Task<DeleteReadResultDto> HandleAsync(DeleteReadNotificationsCommand command, CancellationToken cancellationToken)
    {
        var memberId = await InAppAuthorization.EnsureMemberAsync(executionContext, memberships, command.TenantId, cancellationToken);

        var deleted = await repository.DismissReadAsync(
            command.TenantId, memberId, InAppTime.ToMicroseconds(clock.UtcNow), cancellationToken);

        // Only what changed is announced. A null notificationId: not one entry but several changed.
        if (deleted > 0)
        {
            await publisher.PublishToMemberAsync(
                command.TenantId, memberId, InAppNotificationEvents.NotificationsChanged, new { notificationId = (Guid?)null }, CancellationToken.None);
        }

        return new DeleteReadResultDto(deleted, await repository.CountUnreadAsync(command.TenantId, memberId, cancellationToken));
    }
}
