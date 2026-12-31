using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record MarkCheckItemReadyCommand(Guid TenantId, Guid ItemId) : ICommand<KitchenTicketDto>;

public sealed class MarkCheckItemReadyHandler(
    ITableCheckRepository checks,
    IFloorRepository floors,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    ICheckItemEventPublisher checkItemEvents,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock)
    : ICommandHandler<MarkCheckItemReadyCommand, KitchenTicketDto>
{
    public async Task<KitchenTicketDto> HandleAsync(
        MarkCheckItemReadyCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.KitchenOperate);
        var member = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var itemId = new CheckItemId(command.ItemId);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var check = await CheckByItem.LockAsync(checks, command.TenantId, command.ItemId, cancellationToken);

        var now = clock.UtcNow;
        // La comanda del plato: dice a quién avisar y es lo que se responde.
        var round = check.Rounds.Single(candidate => candidate.Items.Any(item => item.Id == itemId));
        if (check.MarkItemReady(itemId, member, now))
        {
            var item = check.FindItem(itemId);
            auditPublisher.Publish(
                command.TenantId, executionContext.SubjectId, "restaurant.item.ready", "check_item",
                item.Id.Value.ToString(), "success", CheckItemAudit.FieldsOf(check, item), now);
            checkItemEvents.PublishReady(round, item, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            // Cocina también: puede haber otras pantallas mirando.
            await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
            await realtime.KitchenChangedAsync(command.TenantId, check.Id.Value);
        }

        // La comanda y no la cuenta: la cocina no tiene restaurant.table.read y la cuenta lleva precios.
        var tableName = await TableCheckDetails.TableNameAsync(check, floors, cancellationToken);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        return KitchenTickets.ToDto(round, tableName, calendar);
    }
}
