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
    IFloorRepository floors,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock,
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

        var checkId = await checks.FindIdByItemAsync(command.TenantId, itemId, cancellationToken)
            ?? throw TableCheckErrors.ItemNotFound(command.ItemId);
        // El plato se lee por primera vez después del candado: de dos cancelaciones a la vez, una ve la otra.
        var check = await checks.FindWithRoundsAsync(command.TenantId, checkId, forUpdate: true, cancellationToken)
            ?? throw TableCheckErrors.ItemNotFound(command.ItemId);

        var now = clock.UtcNow;
        var item = check.CancelItem(itemId, command.Reason, member, now);
        auditPublisher.Publish(
            command.TenantId, executionContext.SubjectId, "restaurant.item.cancelled", "check_item",
            item.Id.Value.ToString(), "success", CheckItemAudit.FieldsOf(check, item), now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
        if (!item.SkipsKitchen)
        {
            await realtime.KitchenChangedAsync(command.TenantId, check.Id.Value);
        }

        return await TableCheckDetails.BuildAsync(check, floors, tenantClock, cancellationToken);
    }
}
