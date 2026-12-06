using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Lo que imprime la etiqueta de una placa (spec T7 §6.1): el código que se codifica, el pedido y la bodega que da el nombre del archivo.
/// T3b §5.3 suma <c>Kind</c>, el texto impreso («Caja» o «Palet»), y, para una placa de recepción, la orden de compra y el proveedor en lugar del
/// pedido y el cliente.</summary>
public sealed record HandlingUnitLabel(
    string Code,
    string? OrderNumber,
    string? CustomerName,
    string WarehouseCode,
    string? Kind = null,
    string? PurchaseOrderNumber = null,
    string? SupplierName = null);

/// <summary>Arma la etiqueta de una placa con su origen: el pedido de salida o la recepción (T3b §5.3).</summary>
internal static class HandlingUnitLabels
{
    public static string KindText(HandlingUnitKind kind) => kind switch
    {
        HandlingUnitKind.Box => "Caja",
        HandlingUnitKind.Pallet => "Palet",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown handling unit kind."),
    };

    public static HandlingUnitLabel Of(HandlingUnit unit, string warehouseCode, OutboundOrder? order, (HandlingUnitReceiptOrigin Origin, string SupplierName)? receipt) =>
        new(
            unit.Code,
            order?.OrderNumber,
            order?.CustomerName,
            warehouseCode,
            KindText(unit.Kind),
            receipt?.Origin.PurchaseOrderNumber,
            receipt?.SupplierName);
}

/// <summary>Las etiquetas de placa en un solo PDF. Aparte de <see cref="IWmsLabelRenderer"/> (las de ubicación): otra plantilla, el mismo gateway.</summary>
public interface IHandlingUnitLabelRenderer
{
    Task<byte[]> RenderAsync(IReadOnlyList<HandlingUnitLabel> labels, CancellationToken ct);
}

public sealed record GetHandlingUnitQuery(Guid TenantId, Guid HandlingUnitId) : IQuery<HandlingUnitDto>;

public sealed record FindHandlingUnitByCodeQuery(Guid TenantId, string Code) : IQuery<HandlingUnitDto>;

/// <summary>Cuerpo de <c>POST /handling-units/labels</c>: de 1 a 100 placas, sin repetidos.</summary>
public sealed record HandlingUnitLabelsRequest(IReadOnlyList<Guid>? HandlingUnitIds);

public sealed record HandlingUnitLabelsPdf(byte[] Content, string FileName);

public sealed record RenderHandlingUnitLabelsCommand(Guid TenantId, IReadOnlyList<Guid> HandlingUnitIds) : ICommand<HandlingUnitLabelsPdf>
{
    public const int MaxLabels = 100;

    public static RenderHandlingUnitLabelsCommand From(Guid tenantId, HandlingUnitLabelsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.HandlingUnitIds ?? []);
    }
}

public sealed class RenderHandlingUnitLabelsValidator : AbstractValidator<RenderHandlingUnitLabelsCommand>
{
    public RenderHandlingUnitLabelsValidator() =>
        RuleFor(command => command.HandlingUnitIds)
            .Must(ids => ids.Count is >= 1 and <= RenderHandlingUnitLabelsCommand.MaxLabels && ids.Distinct().Count() == ids.Count)
            .WithMessage($"Between 1 and {RenderHandlingUnitLabelsCommand.MaxLabels} distinct handling units are required.");
}

/// <summary>Spec T7 §6.1 y §6.4: leer una placa. La ruta es de lectura, así que una placa que no existe en el tenant es 404
/// <c>wms.handling_unit.not_found</c>; otro tenant no llega hasta acá (403).</summary>
public sealed class HandlingUnitReads(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IHandlingUnitRepository units,
    IOutboundOrderRepository outboundOrders,
    IReceiptRepository receipts,
    IInboundDocumentRepository documents,
    HandlingUnitDtoComposer composer)
    : IQueryHandler<GetHandlingUnitQuery, HandlingUnitDto>, IQueryHandler<FindHandlingUnitByCodeQuery, HandlingUnitDto>
{
    public async Task<HandlingUnitDto> HandleAsync(GetHandlingUnitQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        var unit = await units.FindAsync(query.TenantId, query.HandlingUnitId, cancellationToken) ?? throw NotFound();
        return await ComposeAsync(query.TenantId, unit, cancellationToken);
    }

    public async Task<HandlingUnitDto> HandleAsync(FindHandlingUnitByCodeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        var code = (query.Code ?? string.Empty).Trim().ToUpperInvariant();
        var unit = code.Length is 0 or > HandlingUnit.CodeMaxLength
            ? null
            : await units.FindByCodeAsync(query.TenantId, code, cancellationToken);
        return await ComposeAsync(query.TenantId, unit ?? throw NotFound(), cancellationToken);
    }

    private async Task<HandlingUnitDto> ComposeAsync(Guid tenantId, HandlingUnit unit, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(
            executionContext, tenantId, WmsPermissions.DocumentRead, unit.OwnerId, unit.WarehouseId, cancellationToken);
        var order = unit.SourceType == HandlingUnitSources.OutboundOrder && unit.SourceId is { } outboundOrderId
            ? await outboundOrders.FindUntrackedAsync(tenantId, outboundOrderId, cancellationToken)
            : null;
        var receipt = await HandlingUnitReceiptOrigins.FindAsync(receipts, documents, tenantId, unit, cancellationToken);
        return (await composer.ComposeAsync(tenantId, [unit], order?.OrderNumber, cancellationToken, receipt?.Origin))[0];
    }

    private static ResourceNotFoundException NotFound() => new(WmsErrorCodes.HandlingUnitNotFound, "No encontramos esa placa.");
}

/// <summary>T3b §7: de qué recepción, documento y orden de compra viene una placa de recepción, con el proveedor que imprime su etiqueta.</summary>
internal static class HandlingUnitReceiptOrigins
{
    public static async Task<(HandlingUnitReceiptOrigin Origin, string SupplierName)?> FindAsync(
        IReceiptRepository receipts, IInboundDocumentRepository documents, Guid tenantId, HandlingUnit unit, CancellationToken cancellationToken)
    {
        if (unit.SourceType != HandlingUnitSources.Receipt || unit.SourceId is not { } receiptId)
        {
            return null;
        }

        var documentId = await receipts.FindDocumentIdAsync(tenantId, receiptId, cancellationToken);
        var document = documentId is { } id ? await documents.GetAsync(tenantId, id, cancellationToken) : null;
        return document is null
            ? null
            : (new HandlingUnitReceiptOrigin(receiptId, document.Id, document.SourceNumber), document.SupplierName);
    }
}

/// <summary>
/// Spec T7 §6.1: las etiquetas de placas en un PDF, con <c>wms.pack.perform</c>. Reimprime: una placa ya cerrada también sale («falla la etiqueta:
/// la caja se cierra; la reimpresión es aparte», §7.6 del diseño general). Un id que no es del tenant es 422 <c>wms.handling_unit.invalid</c> (el
/// cuerpo está mal, la ruta existe). Salen en el orden en que llegaron.
/// </summary>
public sealed class RenderHandlingUnitLabelsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IHandlingUnitRepository units,
    IOutboundOrderRepository outboundOrders,
    IWarehouseRepository warehouses,
    IReceiptRepository receipts,
    IInboundDocumentRepository documents,
    IHandlingUnitLabelRenderer renderer,
    IValidator<RenderHandlingUnitLabelsCommand> validator)
    : ICommandHandler<RenderHandlingUnitLabelsCommand, HandlingUnitLabelsPdf>
{
    public async Task<HandlingUnitLabelsPdf> HandleAsync(RenderHandlingUnitLabelsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.PackPerform, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var labels = new List<HandlingUnitLabel>();
        string? warehouseCode = null;
        foreach (var id in command.HandlingUnitIds)
        {
            var unit = await units.FindAsync(command.TenantId, id, cancellationToken)
                ?? throw new WmsDomainException(WmsErrorCodes.HandlingUnitInvalid, "Una de las placas no existe.");
            await authorization.EnsureAsync(
                executionContext, command.TenantId, WmsPermissions.PackPerform, unit.OwnerId, unit.WarehouseId, cancellationToken);
            var order = unit.SourceType == HandlingUnitSources.OutboundOrder && unit.SourceId is { } outboundOrderId
                ? await outboundOrders.FindUntrackedAsync(command.TenantId, outboundOrderId, cancellationToken)
                : null;
            warehouseCode ??= (await warehouses.GetAsync(command.TenantId, new WarehouseId(unit.WarehouseId), cancellationToken))?.Code
                ?? "bodega";
            var receipt = await HandlingUnitReceiptOrigins.FindAsync(receipts, documents, command.TenantId, unit, cancellationToken);
            labels.Add(HandlingUnitLabels.Of(unit, warehouseCode, order, receipt));
        }

        var content = await renderer.RenderAsync(labels, cancellationToken);
        return new HandlingUnitLabelsPdf(content, $"placas-{warehouseCode}.pdf");
    }
}
