using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <param name="Id">Lo genera el cliente: es la clave de idempotencia de la comanda.</param>
public sealed record SendKitchenRoundCommand(
    Guid TenantId, Guid CheckId, Guid Id, IReadOnlyList<KitchenRoundItemRequest>? Items)
    : ICommand<KitchenRoundSending>;

public sealed class SendKitchenRoundValidator : AbstractValidator<SendKitchenRoundCommand>
{
    public SendKitchenRoundValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.Items)
            .NotEmpty()
            .Must(items => items is null || items.Count <= PosLimits.MaxLines)
            .WithMessage($"Envía como máximo {PosLimits.MaxLines} platos.");
        RuleForEach(command => command.Items).NotNull().ChildRules(item =>
        {
            item.RuleFor(value => value.VariantId).NotEmpty();
            item.RuleFor(value => value.Quantity)
                .GreaterThan(0m)
                .LessThanOrEqualTo(PosLimits.MaxQuantity)
                .Must(PosLimits.HasValidScale).WithMessage("La cantidad admite máximo 2 decimales.");
            item.RuleFor(value => value.Note)
                .Must(note => note is null || note.Trim().Length <= RestaurantLimits.ItemNoteMaxLength)
                .WithMessage($"La nota admite máximo {RestaurantLimits.ItemNoteMaxLength} caracteres.")
                .Must(note => note is null || !note.Contains('\0'))
                .WithMessage("La nota tiene un carácter que no se admite.");
        });
    }
}

public sealed class SendKitchenRoundHandler(
    ITableCheckRepository checks,
    IFloorRepository floors,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IPosCashierLookup waiters,
    IMembershipDirectory membershipDirectory,
    IPosProductLookup products,
    IRestaurantSettingsRepository settings,
    IPosCategoryLookup categories,
    ITenantDefaultCurrency tenantDefaultCurrency,
    ITenantPriceRounding priceRounding,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock,
    IValidator<SendKitchenRoundCommand> validator)
    : ICommandHandler<SendKitchenRoundCommand, KitchenRoundSending>
{
    public async Task<KitchenRoundSending> HandleAsync(
        SendKitchenRoundCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.TableServe);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var items = command.Items!;
        var waiter = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var waiterName = await waiters.FindWaiterNameAsync(command.TenantId, waiter.Value, cancellationToken)
            ?? waiter.Value.ToString();

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // El candado de la cuenta serializa dos envíos de la misma comanda: el segundo la relee y es repetición.
        var check = await checks.FindWithRoundsAsync(
                command.TenantId, new TableCheckId(command.CheckId), forUpdate: true, cancellationToken)
            ?? throw TableCheckErrors.NotFound(command.CheckId);
        var roundId = new KitchenRoundId(command.Id);

        // La repetición va antes que la cuenta cerrada y que el catálogo: el reintento de lo ya enviado no falla.
        if (check.FindRound(roundId) is { } sent)
        {
            var requested = items.Select(item => new RequestedCheckItem(item.VariantId, item.Quantity, item.Note)).ToList();
            if (!sent.IsReplayOf(requested))
            {
                throw TableCheckErrors.RoundIdConflict();
            }

            return new KitchenRoundSending(
                await TableCheckDetails.BuildAsync(check, floors, tenantClock, cancellationToken), Created: false);
        }

        check.EnsureOpen();
        if (check.ItemsCount + items.Count > PosLimits.MaxLines)
        {
            throw new ValidationException(
            [
                new ValidationFailure(
                    nameof(command.Items), $"Una cuenta admite máximo {PosLimits.MaxLines} platos sin cancelar."),
            ]);
        }

        var currency = check.Currency ?? await tenantDefaultCurrency.GetAsync(command.TenantId, cancellationToken);
        var inputs = await ResolveItemsAsync(command.TenantId, currency, items, cancellationToken);
        var rounding = await priceRounding.GetAsync(command.TenantId, currency, cancellationToken);
        var now = clock.UtcNow;
        var round = check.SendRound(roundId, inputs, currency, rounding, waiter, waiterName, now);
        auditPublisher.Publish(
            command.TenantId, executionContext.SubjectId, "restaurant.round.sent", "kitchen_round",
            round.Id.Value.ToString(), "success", [$"check:{check.Id.Value}", $"items:{round.Items.Count}"], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
        if (round.KitchenItems.Count > 0)
        {
            await realtime.KitchenChangedAsync(command.TenantId, check.Id.Value);
        }

        return new KitchenRoundSending(
            await TableCheckDetails.BuildAsync(check, floors, tenantClock, cancellationToken), Created: true);
    }

    // El precio, el nombre y la tasa salen del catálogo, nunca del cliente.
    private async Task<IReadOnlyList<CheckItemInput>> ResolveItemsAsync(
        Guid tenantId, string currency, IReadOnlyList<KitchenRoundItemRequest> items, CancellationToken cancellationToken)
    {
        var found = await products.FindManyAsync(
            tenantId, items.Select(item => item.VariantId).Distinct().ToArray(), cancellationToken);
        var excluded = await ExcludedCategoriesAsync(tenantId, cancellationToken);
        var inputs = new List<CheckItemInput>(items.Count);
        var unavailable = new List<int>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (!found.TryGetValue(item.VariantId, out var product)
                || PosProductMapping.UnsellableReason(product, currency) is not null)
            {
                unavailable.Add(index);
                continue;
            }

            inputs.Add(new CheckItemInput(
                product.VariantId, product.ProductId, product.Code, product.Name, item.Quantity,
                product.PriceIn(currency)!.Value, product.TaxPercentage, item.Note,
                product.CategoryId is { } categoryId && excluded.Contains(categoryId)));
        }

        return unavailable.Count == 0 ? inputs : throw CheckItemException.ProductUnavailable(unavailable);
    }

    // La configuración se lee sin candado: la comanda usa la de antes o la de después, y las dos valen. Las categorías sólo se
    // expanden si hay exclusiones: a lo sumo dos consultas por envío. Se expande al enviar y no al guardar, así una hija creada
    // después queda excluida igual.
    private async Task<IReadOnlySet<Guid>> ExcludedCategoriesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var stored = await settings.FindAsync(tenantId, forUpdate: false, cancellationToken);
        if (stored is null || stored.KitchenExcludedCategoryIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        return await categories.ExpandAsync(tenantId, stored.KitchenExcludedCategoryIds, cancellationToken);
    }
}
