using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Comando y no query aunque no escribe: exige <c>purchases.order.manage</c> y corre las mismas reglas de escritura que el
/// alta, en el mismo orden.
/// </summary>
public sealed record PreviewPurchaseOrderCommand(
    Guid TenantId,
    Guid SupplierId,
    string Currency,
    string? Notes,
    IReadOnlyList<PurchaseOrderLineInput> Lines,
    PurchaseOrderFreightInput? Freight = null,
    IReadOnlyList<PurchaseOrderWithholdingInput>? Withholdings = null)
    : ICommand<PurchaseOrderPreviewDto>, IPurchaseOrderWriteCommand;

/// <summary>
/// La vista previa del formulario: el mismo armado de líneas y la misma aritmética que el alta (D-19). Sin repositorio, sin
/// transacción, sin número, sin auditoría y sin membresía: no deja rastro.
/// </summary>
public sealed class PreviewPurchaseOrderHandler(
    IExecutionContext executionContext,
    PurchaseOrderLineBuilder lineBuilder,
    IValidator<PreviewPurchaseOrderCommand> validator)
    : ICommandHandler<PreviewPurchaseOrderCommand, PurchaseOrderPreviewDto>
{
    public async Task<PurchaseOrderPreviewDto> HandleAsync(PreviewPurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var build = await lineBuilder.BuildAsync(command.TenantId, command, cancellationToken);

        var show = build.ShowPrices;
        var priced = build.Lines
            // Spec 2026-12-17: la misma cuenta que la línea guardada; una vinculada calcula sobre su precio con IVA.
            .Select(draft => (Draft: draft, Amounts: PurchaseOrderMath.Line(
                draft.Quantity, draft.UnitCost, draft.Listing?.UnitPrice, draft.TaxRatePercent)!.Value))
            .ToList();
        var lines = priced
            .Select(pair => new PurchaseOrderPreviewLineDto(
                // Externa: la variante propia. Vinculada: la del mayorista, con su precio de lista (mayorista fase 3).
                pair.Draft.Listing?.SupplierVariantId ?? pair.Draft.VariantId!.Value,
                pair.Draft.Code,
                pair.Draft.Name,
                pair.Draft.TaxRatePercent,
                show ? pair.Amounts.Subtotal : null,
                show && pair.Draft.Listing is { } listing
                    ? new PurchaseOrderListPriceDto(listing.BasePrice, listing.DiscountPercent, listing.UnitPrice)
                    : null))
            .ToList();
        // Spec 2026-12-18 (R5): el envío y las retenciones del borrador (sólo una externa los trae: el armado de líneas rechaza la
        // vinculada) se suman con la misma aritmética del dominio que usa el alta.
        var totals = PurchaseOrderMath.Sum(priced.Select(pair => (pair.Amounts.Subtotal, pair.Amounts.Tax)), PurchaseOrderWriteRules.ChargesOf(command));

        return new PurchaseOrderPreviewDto(lines, show ? PurchaseOrderComposer.ToDetailTotals(totals) : null, build.Currency, show);
    }
}
