using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record CancelCheckItemCommand(Guid TenantId, Guid ItemId, string? Reason) : ICommand<TableCheckDetailDto>;

public sealed class CancelCheckItemValidator : AbstractValidator<CancelCheckItemCommand>
{
    public CancelCheckItemValidator()
    {
        // El motivo vacío no se valida aquí: lo dice el dominio con restaurant.item.reason_required.
        RuleFor(command => command.Reason)
            .Must(reason => reason is null || reason.Trim().Length <= PosLimits.VoidReasonMaxLength)
            .WithMessage($"El motivo admite máximo {PosLimits.VoidReasonMaxLength} caracteres.")
            .Must(reason => reason is null || !reason.Contains('\0'))
            .WithMessage("El motivo tiene un carácter que no se admite.");
    }
}

public sealed class CancelCheckItemHandler(
    ITableCheckRepository checks,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    TableCheckDetails details,
    IValidator<CancelCheckItemCommand> validator)
    : ICommandHandler<CancelCheckItemCommand, TableCheckDetailDto>
{
    public async Task<TableCheckDetailDto> HandleAsync(
        CancelCheckItemCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.ItemCancel);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var member = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var itemId = new CheckItemId(command.ItemId);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var check = await CheckByItem.LockAsync(checks, command.TenantId, command.ItemId, cancellationToken);

        var now = clock.UtcNow;
        var item = check.CancelItem(itemId, command.Reason, member, now);
        auditPublisher.Publish(
            command.TenantId, executionContext.SubjectId, "restaurant.item.cancelled", "check_item",
            item.Id.Value.ToString(), "success", CheckItemAudit.FieldsOf(check, item), now);
        // Cancelar lo último que faltaba de una cuenta con pagos la cierra (spec 913).
        if (check.Status == TableCheckStatus.Charged)
        {
            auditPublisher.Publish(
                command.TenantId, executionContext.SubjectId, "restaurant.check.charged", "table_check",
                check.Id.Value.ToString(), "success", [$"cancelledItem:{item.Id.Value}"], now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
        if (!item.SkipsKitchen)
        {
            await realtime.KitchenChangedAsync(command.TenantId, check.Id.Value);
        }

        return await details.BuildAsync(check, cancellationToken);
    }
}
