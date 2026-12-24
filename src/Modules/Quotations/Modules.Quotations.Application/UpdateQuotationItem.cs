using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record UpdateQuotationItemCommand(
    Guid TenantId, Guid QuotationId, Guid ItemId, decimal Quantity) : ICommand<QuotationDto>;

public sealed class UpdateQuotationItemValidator : AbstractValidator<UpdateQuotationItemCommand>
{
    public UpdateQuotationItemValidator()
    {
        RuleFor(command => command.Quantity).IsLineQuantity();
    }
}

// Spec 2026-10-15 §4.4: una cotización Converted queda congelada. Editar el pedido pendiente se
// hace sobre el pedido (SaveOrderEdits / AddOrderItems), no por acá: este handler sólo edita
// Draft y Sent, y el dominio responde quotation.quotation.not_editable para el resto.
public sealed class UpdateQuotationItemHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationProductPricingLookup pricingLookup,
    IQuotationSettingsStore settingsStore,
    ITenantPriceRounding priceRounding,
    IMembershipDirectory membershipDirectory,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<UpdateQuotationItemCommand> validator,
    ITenantModules tenantModules)
    : ICommandHandler<UpdateQuotationItemCommand, QuotationDto>
{
    public async Task<QuotationDto> HandleAsync(
        UpdateQuotationItemCommand command,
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
        ProjectPlanGuard.EnsureNone(quotation);
        ProjectScopeApplication.EnsureManualLines(quotation);

        // Mismo código que Quotation.UpdateItemQuantity usaría si se le pasara un id
        // desconocido: se busca acá primero porque hace falta el VariantId de la línea antes de
        // poder resolver su descuento.
        var item = quotation.Items.FirstOrDefault(item => item.Id.Value == command.ItemId)
            ?? throw new QuotationsDomainException(
                "quotation.item.not_found", "The quotation item was not found.");
        // Antes de que UpdateItemQuantity la pise: el historial dice de cuánto a cuánto.
        var previousQuantity = item.Quantity;

        // US-4: la cantidad nueva puede caer en otra escala del mismo producto, así que el
        // descuento se vuelve a resolver — nunca se conserva el anterior. La tasa de impuesto, en
        // cambio, es la que la línea ya tiene guardada (spec 2026-12-08, conservar la tasa guardada).
        var pricing = await QuotationProductPricingResolver.ResolveAsync(
            pricingLookup,
            command.TenantId,
            item.VariantId,
            command.Quantity,
            quotation.Currency, quotation.IsRetail,
            cancellationToken);

        var updatedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var format = await HistoryFormat.ReadAsync(tenantDirectory, command.TenantId, cancellationToken);

        var now = clock.UtcNow;
        quotation.UpdateItemQuantity(
            item.Id,
            command.Quantity,
            pricing.Pricing.DiscountPercentage,
            item.ProductTaxRate,
            updatedBy,
            now);

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Edited,
            updatedBy,
            QuotationChangeSummary.ItemQuantityChanged(
                pricing.Name, previousQuantity, command.Quantity, format),
            now));
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.quotation.item_updated",
            quotation.Id.ToString(),
            "success",
            now);

        // Antes de mirar el total: cambiar la cantidad de una línea mueve el tramo de las otras
        // que agrupan con ella, y con eso el total. El descuento que trajo UpdateQuantity es
        // provisional.
        await QuotationPricingRecalculation.ApplyAsync(
            pricingLookup, settingsStore, priceRounding, command.TenantId, quotation, now, cancellationToken);
        // Con el total ya recalculado y antes de persistir: consumidor final de una empresa de España tiene tope.
        quotation.EnsureFinalConsumerWithinLimit();

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return quotation.ToDto();
    }
}
