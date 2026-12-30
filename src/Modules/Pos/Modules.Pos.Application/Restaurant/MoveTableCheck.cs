using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record MoveTableCheckCommand(Guid TenantId, Guid CheckId, Guid TableId) : ICommand<TableCheckDto>;

public sealed class MoveTableCheckValidator : AbstractValidator<MoveTableCheckCommand>
{
    public MoveTableCheckValidator() => RuleFor(command => command.TableId).NotEmpty();
}

public sealed class MoveTableCheckHandler(
    IFloorRepository floors,
    ITableCheckRepository checks,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock,
    IValidator<MoveTableCheckCommand> validator)
    : ICommandHandler<MoveTableCheckCommand, TableCheckDto>
{
    public async Task<TableCheckDto> HandleAsync(MoveTableCheckCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.TableServe);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        // Sin membresía activa no se atiende. Cualquier mesero mueve cualquier cuenta (D-21).
        await PosCashierResolver.ResolveAsync(membershipDirectory, executionContext, command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // El orden de candados es siempre salón y después cuenta.
        var floor = await floors.FindAsync(command.TenantId, FloorLock.Share, cancellationToken);
        var check = await checks.FindWithRoundsAsync(
                command.TenantId, new TableCheckId(command.CheckId), forUpdate: true, cancellationToken)
            ?? throw TableCheckErrors.NotFound(command.CheckId);
        var table = floor?.FindTable(command.TableId) ?? throw TableCheckErrors.TableNotFound();

        // Una cuenta liberada responde closed (lo dice MoveTo), no occupied.
        if (check.Status == TableCheckStatus.Open && check.TableId != table.Id
            && await checks.HasOpenAsync(command.TenantId, table.Id, cancellationToken))
        {
            throw TableCheckErrors.TableOccupied();
        }

        // Se guarda antes de mover: la cuenta ya no la recuerda después.
        var previousTableId = check.TableId;
        if (check.MoveTo(table))
        {
            var now = clock.UtcNow;
            auditPublisher.Publish(
                command.TenantId, executionContext.SubjectId, "restaurant.check.moved", "table_check",
                check.Id.Value.ToString(), "success", [$"tableId:{previousTableId}->{table.Id}"], now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
            // La cocina cambia de nombre de mesa, también en los cancelados que todavía muestra.
            if (check.Rounds.Any(round => round.KitchenItems.Count > 0))
            {
                await realtime.KitchenChangedAsync(command.TenantId, check.Id.Value);
            }
        }

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        return FloorMapping.ToDto(check, calendar);
    }
}
