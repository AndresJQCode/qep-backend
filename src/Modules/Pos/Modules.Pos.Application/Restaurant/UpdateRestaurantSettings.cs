using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record UpdateRestaurantSettingsCommand(Guid TenantId, IReadOnlyList<Guid>? KitchenExcludedCategoryIds)
    : ICommand<RestaurantSettingsDto>;

public sealed class UpdateRestaurantSettingsValidator : AbstractValidator<UpdateRestaurantSettingsCommand>
{
    public UpdateRestaurantSettingsValidator()
    {
        RuleFor(command => command.KitchenExcludedCategoryIds)
            .NotNull()
            .Must(ids => ids is null || ids.Count <= RestaurantLimits.MaxKitchenExcludedCategories)
            .WithMessage($"Elige como máximo {RestaurantLimits.MaxKitchenExcludedCategories} categorías.")
            .Must(ids => ids is null || !ids.Contains(Guid.Empty))
            .WithMessage("Hay una categoría sin identificador.");
    }
}

public sealed class UpdateRestaurantSettingsHandler(
    IRestaurantSettingsRepository settings,
    IPosCategoryLookup categories,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<UpdateRestaurantSettingsCommand> validator)
    : ICommandHandler<UpdateRestaurantSettingsCommand, RestaurantSettingsDto>
{
    public async Task<RestaurantSettingsDto> HandleAsync(
        UpdateRestaurantSettingsCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.LayoutManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var ids = command.KitchenExcludedCategoryIds!;
        await EnsureCategoriesExistAsync(command.TenantId, ids, cancellationToken);

        try
        {
            return await SaveAsync(command.TenantId, ids, cancellationToken);
        }
        // Dos primeros guardados a la vez: no había fila que bloquear. Limpiar y repetir una vez, ya con la fila.
        catch (PosDomainException exception) when (exception.Code == "restaurant.settings.already_created")
        {
            await unitOfWork.ResetAsync(cancellationToken);
            return await SaveAsync(command.TenantId, ids, cancellationToken);
        }
    }

    private async Task EnsureCategoriesExistAsync(
        Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var existing = (await categories.ListNodesAsync(tenantId, cancellationToken)).Select(node => node.Id).ToHashSet();
        if (!ids.All(existing.Contains))
        {
            throw new ValidationException(
            [
                new ValidationFailure(
                    nameof(UpdateRestaurantSettingsCommand.KitchenExcludedCategoryIds),
                    "Esta categoría ya no existe. Recarga la página."),
            ]);
        }
    }

    private async Task<RestaurantSettingsDto> SaveAsync(
        Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var stored = await settings.FindAsync(tenantId, forUpdate: true, cancellationToken);
        var current = stored ?? RestaurantSettings.CreateDefault(tenantId);
        var now = clock.UtcNow;

        // Guardar el mismo conjunto no escribe ni audita.
        if (current.Replace(ids, now))
        {
            if (stored is null)
            {
                settings.Add(current);
            }

            auditPublisher.Publish(
                tenantId, executionContext.SubjectId, "restaurant.settings.updated", "restaurant_settings",
                tenantId.ToString(), "success", ["kitchenExcludedCategoryIds"], now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return new RestaurantSettingsDto([.. current.KitchenExcludedCategoryIds]);
    }
}
