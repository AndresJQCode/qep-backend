using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record RequestTableCheckBillCommand(Guid TenantId, Guid CheckId) : ICommand<TableCheckDto>;

/// <summary>El mesero pide la cuenta (spec 911): deja una marca con fecha; no cambia el estado ni cobra.</summary>
public sealed class RequestTableCheckBillHandler(
    ITableCheckRepository checks,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock)
    : ICommandHandler<RequestTableCheckBillCommand, TableCheckDto>
{
    public async Task<TableCheckDto> HandleAsync(
        RequestTableCheckBillCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.TableServe);
        await PosCashierResolver.ResolveAsync(membershipDirectory, executionContext, command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var check = await checks.FindAsync(
                command.TenantId, new TableCheckId(command.CheckId), forUpdate: true, cancellationToken)
            ?? throw TableCheckErrors.NotFound(command.CheckId);
        var now = clock.UtcNow;
        if (check.RequestBill(now))
        {
            auditPublisher.Publish(
                command.TenantId, executionContext.SubjectId, "restaurant.check.bill_requested", "table_check",
                check.Id.Value.ToString(), "success", [$"tableId:{check.TableId}"], now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
        }

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        return FloorMapping.ToDto(check, calendar);
    }
}
