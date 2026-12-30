using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record ReleaseTableCheckCommand(Guid TenantId, Guid CheckId) : ICommand<TableCheckDto>;

public sealed class ReleaseTableCheckHandler(
    ITableCheckRepository checks,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock)
    : ICommandHandler<ReleaseTableCheckCommand, TableCheckDto>
{
    public async Task<TableCheckDto> HandleAsync(ReleaseTableCheckCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.TableServe);
        var member = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Sólo la cuenta: liberar no toca el salón ni su versión.
        var check = await checks.FindAsync(
                command.TenantId, new TableCheckId(command.CheckId), forUpdate: true, cancellationToken)
            ?? throw TableCheckErrors.NotFound(command.CheckId);
        var now = clock.UtcNow;
        if (check.Release(member, now))
        {
            auditPublisher.Publish(
                command.TenantId, executionContext.SubjectId, "restaurant.check.released", "table_check",
                check.Id.Value.ToString(), "success", [$"tableId:{check.TableId}"], now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
        }

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        return FloorMapping.ToDto(check, calendar);
    }
}
