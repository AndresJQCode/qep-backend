using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record AddQuotationItemCommand(
    Guid TenantId, Guid QuotationId, Guid VariantId, decimal Quantity) : ICommand<QuotationDto>;

public sealed class AddQuotationItemValidator : AbstractValidator<AddQuotationItemCommand>
{
    public AddQuotationItemValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.Quantity).IsLineQuantity();
    }
}

public sealed class AddQuotationItemHandler(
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
    IValidator<AddQuotationItemCommand> validator,
    ITenantModules tenantModules)
    : ICommandHandler<AddQuotationItemCommand, QuotationDto>
{
    public async Task<QuotationDto> HandleAsync(
        AddQuotationItemCommand command,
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

        // US-3/US-4: precio base, descuento por escala e impuesto del producto, resueltos
        // contra el catálogo del tenant para la cantidad pedida — y en la moneda de la
        // cotización, que fija su cuenta de cobro.
        var pricing = await QuotationProductPricingResolver.ResolveAsync(
            pricingLookup,
            command.TenantId,
            command.VariantId,
            command.Quantity,
            quotation.Currency, quotation.IsRetail,
            cancellationToken);

        var updatedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var format = await HistoryFormat.ReadAsync(tenantDirectory, command.TenantId, cancellationToken);

        var now = clock.UtcNow;
        quotation.AddItem(
            QuotationItemId.New(),
            command.VariantId,
            pricing.ProductId,
            command.Quantity,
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
            QuotationChangeSummary.ItemAdded(pricing.Name, command.Quantity, format),
            now));
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.quotation.item_added",
            quotation.Id.ToString(),
            "success",
            now);

        // El descuento que llevó AddItem es provisional: la línea nueva puede cambiar el tramo de
        // las que ya estaban (agrupación) y mueve el total contra el que se mide la compra mínima.
        // El que vale sale de acá.
        await QuotationPricingRecalculation.ApplyAsync(
            pricingLookup, settingsStore, priceRounding, command.TenantId, quotation, now, cancellationToken);
        // Con el total ya recalculado y antes de persistir: consumidor final de una empresa de España tiene tope.
        quotation.EnsureFinalConsumerWithinLimit();

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return quotation.ToDto();
    }
}
