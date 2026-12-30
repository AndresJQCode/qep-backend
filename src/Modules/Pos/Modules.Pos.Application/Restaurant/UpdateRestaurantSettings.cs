using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <param name="SuggestedTipPercentage">Ausente o nulo conserva el guardado: un cliente anterior a la propina no lo pisa.</param>
public sealed record UpdateRestaurantSettingsCommand(
    Guid TenantId, IReadOnlyList<Guid>? KitchenExcludedCategoryIds, decimal? SuggestedTipPercentage = null)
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
        RuleFor(command => command.SuggestedTipPercentage)
            .InclusiveBetween(0m, RestaurantLimits.MaxSuggestedTipPercentage)
            .WithMessage($"La propina sugerida va de 0 a {RestaurantLimits.MaxSuggestedTipPercentage:0}.")
            .Must(percentage => percentage is null || PosLimits.HasValidScale(percentage.Value))
            .WithMessage("La propina sugerida admite máximo 2 decimales.");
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
            return await SaveAsync(command.TenantId, ids, command.SuggestedTipPercentage, cancellationToken);
        }
        // Dos primeros guardados a la vez: no había fila que bloquear. Limpiar y repetir una vez, ya con la fila.
        catch (PosDomainException exception) when (exception.Code == "restaurant.settings.already_created")
        {
            await unitOfWork.ResetAsync(cancellationToken);
            return await SaveAsync(command.TenantId, ids, command.SuggestedTipPercentage, cancellationToken);
        }
    }

    private async Task EnsureCategoriesExistAsync(
        Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var existing = await categories.ExpandAsync(tenantId, ids, cancellationToken);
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
        Guid tenantId, IReadOnlyList<Guid> ids, decimal? tip, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var stored = await settings.FindAsync(tenantId, forUpdate: true, cancellationToken);
        var current = stored ?? RestaurantSettings.CreateDefault(tenantId);
        var now = clock.UtcNow;

        // Se auditan sólo los campos que cambiaron; si nada cambió, no escribe ni audita.
        var changed = new List<string>();
        if (current.Replace(ids, now))
        {
            changed.Add("kitchenExcludedCategoryIds");
        }

        if (tip is { } percentage && current.ChangeSuggestedTip(percentage, now))
        {
            changed.Add("suggestedTipPercentage");
        }

        if (changed.Count > 0)
        {
            if (stored is null)
            {
                settings.Add(current);
            }

            auditPublisher.Publish(
                tenantId, executionContext.SubjectId, "restaurant.settings.updated", "restaurant_settings",
                tenantId.ToString(), "success", changed, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return new RestaurantSettingsDto([.. current.KitchenExcludedCategoryIds], current.SuggestedTipPercentage);
    }
}
