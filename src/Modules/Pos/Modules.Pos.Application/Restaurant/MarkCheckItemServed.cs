using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record MarkCheckItemServedCommand(Guid TenantId, Guid ItemId) : ICommand<TableCheckDetailDto>;

public sealed class MarkCheckItemServedHandler(
    ITableCheckRepository checks,
    IFloorRepository floors,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock)
    : ICommandHandler<MarkCheckItemServedCommand, TableCheckDetailDto>
{
    public async Task<TableCheckDetailDto> HandleAsync(
        MarkCheckItemServedCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.TableServe);
        var member = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var itemId = new CheckItemId(command.ItemId);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var check = await CheckByItem.LockAsync(checks, command.TenantId, command.ItemId, cancellationToken);

        var now = clock.UtcNow;
        if (check.MarkItemServed(itemId, member, now))
        {
            var item = check.FindItem(itemId);
            auditPublisher.Publish(
                command.TenantId, executionContext.SubjectId, "restaurant.item.served", "check_item",
                item.Id.Value.ToString(), "success", CheckItemAudit.FieldsOf(check, item), now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
            if (!item.SkipsKitchen)
            {
                await realtime.KitchenChangedAsync(command.TenantId, check.Id.Value);
            }
        }

        return await TableCheckDetails.BuildAsync(check, floors, tenantClock, cancellationToken);
    }
}
