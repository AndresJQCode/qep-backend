using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Las etiquetas de las placas de una recepción (T3b D-8). El cuerpo es el de <c>POST /handling-units/labels</c>.</summary>
public sealed record RenderReceiptHandlingUnitLabelsCommand(Guid TenantId, Guid ReceiptId, IReadOnlyList<Guid> HandlingUnitIds)
    : ICommand<HandlingUnitLabelsPdf>
{
    public static RenderReceiptHandlingUnitLabelsCommand From(Guid tenantId, Guid receiptId, HandlingUnitLabelsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, receiptId, request.HandlingUnitIds ?? []);
    }
}

public sealed class RenderReceiptHandlingUnitLabelsValidator : AbstractValidator<RenderReceiptHandlingUnitLabelsCommand>
{
    public RenderReceiptHandlingUnitLabelsValidator() =>
        RuleFor(command => command.HandlingUnitIds)
            .Must(ids => ids.Count is >= 1 and <= RenderHandlingUnitLabelsCommand.MaxLabels && ids.Distinct().Count() == ids.Count)
            .WithMessage($"Between 1 and {RenderHandlingUnitLabelsCommand.MaxLabels} distinct handling units are required.");
}

/// <summary>
/// Spec T3b §5.3 y D-8: quien recibe imprime y reimprime las etiquetas de las cajas y palets de su recepción con <c>wms.receipt.perform</c>
/// (la ruta de T7 exige <c>wms.pack.perform</c>). Sólo placas de esa recepción: otra (de otra recepción, de salida o que no existe en el tenant)
/// es 422 <c>wms.receipt.handling_unit_invalid</c>. Reimprime en cualquier estado de la recepción y de la placa. Salen en el orden en que llegaron,
/// con el tipo, la orden de compra y el proveedor.
/// </summary>
public sealed class RenderReceiptHandlingUnitLabelsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IReceiptRepository receipts,
    IInboundDocumentRepository documents,
    IHandlingUnitRepository units,
    IWarehouseRepository warehouses,
    IHandlingUnitLabelRenderer renderer,
    IValidator<RenderReceiptHandlingUnitLabelsCommand> validator)
    : ICommandHandler<RenderReceiptHandlingUnitLabelsCommand, HandlingUnitLabelsPdf>
{
    public async Task<HandlingUnitLabelsPdf> HandleAsync(RenderReceiptHandlingUnitLabelsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptPerform, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var receipt = await receipts.GetAsync(command.TenantId, command.ReceiptId, cancellationToken)
            ?? throw WmsNotFound.Receipt(command.ReceiptId);
        var document = await documents.GetAsync(command.TenantId, receipt.InboundDocumentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(receipt.InboundDocumentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ReceiptPerform, document.OwnerId, document.WarehouseId, cancellationToken);

        var warehouseCode = (await warehouses.GetAsync(command.TenantId, new WarehouseId(document.WarehouseId), cancellationToken))?.Code
            ?? "bodega";
        var origin = (new HandlingUnitReceiptOrigin(receipt.Id, document.Id, document.SourceNumber), document.SupplierName);
        var labels = new List<HandlingUnitLabel>(command.HandlingUnitIds.Count);
        foreach (var id in command.HandlingUnitIds)
        {
            var unit = await units.FindAsync(command.TenantId, id, cancellationToken);
            if (unit is null || unit.SourceType != HandlingUnitSources.Receipt || unit.SourceId != receipt.Id)
            {
                throw new WmsDomainException(WmsErrorCodes.ReceiptHandlingUnitInvalid, "Una de las cajas o palets no es de esta recepción.");
            }

            labels.Add(HandlingUnitLabels.Of(unit, warehouseCode, null, origin));
        }

        var content = await renderer.RenderAsync(labels, cancellationToken);
        return new HandlingUnitLabelsPdf(content, $"placas-{warehouseCode}.pdf");
    }
}
