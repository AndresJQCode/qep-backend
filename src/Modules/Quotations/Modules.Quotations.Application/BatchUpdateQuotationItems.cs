using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>Una línea a agregar, dentro de la tanda — mismos dos datos que
/// <see cref="AddQuotationItemCommand"/>, sin tenant ni cotización porque ya viajan una sola
/// vez en el comando que la contiene. Por variante (spec 2026-10-20 §4).</summary>
public sealed record QuotationItemAddition(Guid VariantId, decimal Quantity);

/// <summary>
/// Varias altas y bajas de línea en una sola operación — lo que pide la modal "Agregar
/// productos" al guardar: antes cada alta o cada baja era su propio <c>POST</c>/<c>DELETE</c>,
/// una cadena de escrituras en serie sobre la misma cotización con su propia chance de chocar
/// por concurrencia optimista entre una y la siguiente. Acá se cargan el agregado una sola vez,
/// se aplican todas las altas y bajas sobre esa misma instancia, y se guarda una sola vez.
/// </summary>
public sealed record BatchUpdateQuotationItemsCommand(
    Guid TenantId,
    Guid QuotationId,
    IReadOnlyList<QuotationItemAddition> ToAdd,
    IReadOnlyList<Guid> ToRemoveItemIds) : ICommand<QuotationDto>;

public sealed class BatchUpdateQuotationItemsValidator
    : AbstractValidator<BatchUpdateQuotationItemsCommand>
{
    public BatchUpdateQuotationItemsValidator()
    {
        RuleForEach(command => command.ToAdd).ChildRules(item =>
        {
            item.RuleFor(addition => addition.VariantId).NotEmpty();
            item.RuleFor(addition => addition.Quantity).GreaterThan(0m);
        });
        // Una tanda vacía no es un pedido — es el caso de "Guardar" sin haber cambiado nada,
        // y la pantalla ya lo evita deshabilitando el botón. Que llegue igual (una URL escrita a
        // mano) no tiene nada que hacer acá.
        RuleFor(command => command)
            .Must(command => command.ToAdd.Count > 0 || command.ToRemoveItemIds.Count > 0)
            .WithMessage("The batch must include at least one addition or removal.");
    }
}

public sealed class BatchUpdateQuotationItemsHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationProductPricingLookup pricingLookup,
    IQuotationSettingsStore settingsStore,
    ITenantPriceRounding priceRounding,
    ShippingResolver shippingResolver,
    IQuotationProductLookup productLookup,
    IMembershipDirectory membershipDirectory,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<BatchUpdateQuotationItemsCommand> validator,
    ITenantModules tenantModules)
    : ICommandHandler<BatchUpdateQuotationItemsCommand, QuotationDto>
{
    public async Task<QuotationDto> HandleAsync(
        BatchUpdateQuotationItemsCommand command,
        CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, QuotationsPermissions.QuotationManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var quotation = await repository.FindAsync(
            command.TenantId, new QuotationId(command.QuotationId), cancellationToken)
            ?? throw QuotationNotFound.For(command.QuotationId);
        await ProjectModuleGuard.EnsureAsync(
            tenantModules, command.TenantId, quotation.Kind, cancellationToken);
        ProjectScopeApplication.EnsureManualLines(quotation);

        var updatedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var format = await HistoryFormat.ReadAsync(tenantDirectory, command.TenantId, cancellationToken);
        var now = clock.UtcNow;

        // Los nombres de los productos que se sacan, para el resumen del historial de cada
        // baja — una sola ida al catálogo para toda la tanda en vez de una por línea (mismo
        // criterio que ListQuotationsHandler resolviendo nombres de cliente).
        var removedVariantIds = command.ToRemoveItemIds
            .Select(itemId => quotation.Items.FirstOrDefault(item => item.Id.Value == itemId))
            .Where(item => item is not null)
            .Select(item => item!.VariantId)
            .Distinct()
            .ToArray();
        var removedProductNames = removedVariantIds.Length == 0
            ? new Dictionary<Guid, QuotationVariantRef>()
            : await productLookup.FindManyAsync(
                command.TenantId, removedVariantIds, cancellationToken);

        // Bajas primero: si una alta y una baja compartieran producto —no debería pasar, la
        // modal no lo ofrece— sacar antes que sumar es el orden que no se pisa a sí mismo.
        foreach (var itemId in command.ToRemoveItemIds)
        {
            var removed = quotation.Items.FirstOrDefault(item => item.Id.Value == itemId);
            var productName = removed is not null
                && removedProductNames.TryGetValue(removed.VariantId, out var removedProduct)
                    ? removedProduct.Name
                    : "un producto";

            // El propio agregado traduce un itemId desconocido a quotation.item.not_found.
            quotation.RemoveItem(new QuotationItemId(itemId), updatedBy, now);

            repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                QuotationHistoryEntryId.New(),
                quotation.Id,
                QuotationHistoryEventType.Edited,
                updatedBy,
                QuotationChangeSummary.ItemRemoved(productName),
                now));
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                "quotation.quotation.item_removed",
                quotation.Id.ToString(),
                "success",
                now);
        }

        // Una sola lectura del catálogo para todas las altas, y ninguna si la tanda sólo saca. Va
        // después de las bajas para que un itemId desconocido siga rechazando primero.
        var products = await QuotationProductPricingResolver.FindVariantsAsync(
            pricingLookup,
            command.TenantId,
            command.ToAdd.Select(addition => addition.VariantId),
            cancellationToken);

        foreach (var addition in command.ToAdd)
        {
            // US-3/US-4: precio base, descuento por escala e impuesto del producto, resueltos
            // contra el catálogo del tenant para la cantidad pedida — y en la moneda de la
            // cotización, que fija su cuenta de cobro.
            var pricing = QuotationProductPricingResolver.Resolve(
                products.GetValueOrDefault(addition.VariantId),
                command.TenantId,
                addition.VariantId,
                addition.Quantity,
                quotation.Currency, quotation.IsRetail);

            quotation.AddItem(
                QuotationItemId.New(),
                addition.VariantId,
                pricing.ProductId,
                addition.Quantity,
                pricing.Pricing.UnitPrice,
                pricing.Pricing.DiscountPercentage,
                pricing.Pricing.TaxPercentage,
                updatedBy,
                now,
                pricing.Kind,
                pricing.SalesUnit);

            repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                QuotationHistoryEntryId.New(),
                quotation.Id,
                QuotationHistoryEventType.Edited,
                updatedBy,
                QuotationChangeSummary.ItemAdded(pricing.Name, addition.Quantity, format),
                now));
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                "quotation.quotation.item_added",
                quotation.Id.ToString(),
                "success",
                now);
        }

        // Una sola vez al final de la tanda, no por línea: el descuento depende de la cotización
        // entera, así que resolverlo en medio del lote lo calcularía contra un estado a medio
        // aplicar.
        await QuotationPricingRecalculation.ApplyAsync(
            pricingLookup, settingsStore, priceRounding, command.TenantId, quotation, now, cancellationToken);
        // Después del recálculo, que baja la regla de redondeo vigente: toda línea y el envío al impuesto de hoy.
        await CurrentTaxRefresh.RefreshAsync(
            quotation, pricingLookup, shippingResolver, command.TenantId, now, cancellationToken);

        // Una sola escritura para toda la tanda: es justo lo que esto reemplaza — antes,
        // guardar tres altas y una baja eran cuatro viajes a la base, cada uno con su propia
        // versión y su propia chance de chocar contra otra pestaña editando la misma cotización.
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return quotation.ToDto();
    }
}
