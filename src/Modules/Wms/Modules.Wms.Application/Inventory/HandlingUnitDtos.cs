using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Una línea del contenido de una placa: variante, lote, estado y cantidad en unidad base. <c>Status</c> llega con T3b: una placa
/// de recepción puede tener <c>Received</c> y <c>Quarantine</c> a la vez, así que la misma variante y lote pueden venir en dos renglones.
/// <para>Spec serie §7: <c>Serials</c> son las series de ese renglón dentro de la placa, en orden de texto (vacía si la variante no es por serie):
/// la pantalla de empaque, la de despacho y la etiqueta dibujan qué series lleva la caja sin otra lectura.</para></summary>
public sealed record HandlingUnitContentDto(
    Guid VariantId, string Code, string Name, Guid? LotId, string? LotCode, decimal Quantity, string Status, IReadOnlyList<string>? Serials = null)
{
    /// <summary>Siempre presente: vacía, nunca nula (spec serie §7).</summary>
    public IReadOnlyList<string> Serials { get; init; } = Serials ?? [];
}

/// <summary>
/// La placa (spec T7 §6.3; «Placa» para la persona, <c>HandlingUnit</c> en el contrato). BFF: <c>Contents</c> viaja completo porque la etiqueta,
/// la pantalla de empaque y la de despacho lo dibujan sin pedir el saldo, y <c>LocationCode</c> y <c>OrderNumber</c> evitan otra lectura. Sin saldo
/// (una <c>Closed</c>), <c>Contents</c> va vacío. T3b §7 agrega el origen: <c>SourceType</c> (<c>OutboundOrder</c> o <c>Receipt</c>) y, para una
/// placa de recepción, <c>ReceiptId</c>, <c>InboundDocumentId</c> y <c>PurchaseOrderNumber</c>, para que la app de recepción y la consola la
/// ubiquen sin leer la recepción.
/// <para>T4b §6.3: <c>PutawayTaskId</c> y <c>PutawayTaskNumber</c> (su <c>Putaway</c> de placa abierto) y <c>OpenIncidentCount</c> (las novedades de
/// recepción abiertas con esa placa). Por qué viajan: la app escanea la etiqueta <c>HU:</c> en el muelle y con esto sabe si la placa ya tiene
/// tarea (reclamarla directo) o por qué no (espera al supervisor), sin listar tareas ni novedades.</para>
/// </summary>
public sealed record HandlingUnitDto(
    Guid Id,
    string Code,
    string Kind,
    string Status,
    Guid WarehouseId,
    Guid LocationId,
    string LocationCode,
    Guid OwnerId,
    Guid? OutboundOrderId,
    string? OrderNumber,
    IReadOnlyList<HandlingUnitContentDto> Contents,
    long Version,
    string SourceType,
    Guid? ReceiptId,
    Guid? InboundDocumentId,
    string? PurchaseOrderNumber,
    Guid? PutawayTaskId = null,
    string? PutawayTaskNumber = null,
    int OpenIncidentCount = 0);

/// <summary>De qué recepción viene una placa (T3b §5.1): la recepción, su documento y el número de la orden de compra.</summary>
public sealed record HandlingUnitReceiptOrigin(Guid ReceiptId, Guid InboundDocumentId, string PurchaseOrderNumber);

/// <summary>Arma los <see cref="HandlingUnitDto"/>: el contenido sale del ledger, los códigos de las ubicaciones, el producto de Catalog y el
/// código del lote de los lotes.</summary>
public sealed class HandlingUnitDtoComposer(
    IHandlingUnitRepository units,
    IWarehouseRepository warehouses,
    IWmsCatalogReader catalog,
    ILotRepository lots,
    IWarehouseTaskRepository tasks,
    IIncidentRepository incidents,
    ISerialUnitRepository serialUnits)
{
    /// <param name="orderNumber">El número del pedido de salida, para las placas de empaque.</param>
    /// <param name="receiptOrigin">La recepción, para las placas de recepción (T3b).</param>
    public async Task<IReadOnlyList<HandlingUnitDto>> ComposeAsync(
        Guid tenantId,
        IReadOnlyList<HandlingUnit> handlingUnits,
        string? orderNumber,
        CancellationToken cancellationToken,
        HandlingUnitReceiptOrigin? receiptOrigin = null)
    {
        ArgumentNullException.ThrowIfNull(handlingUnits);
        if (handlingUnits.Count == 0)
        {
            return [];
        }

        var contents = await units.ListContentsByStatusAsync(tenantId, [.. handlingUnits.Select(unit => unit.Id)], cancellationToken);
        var codes = await warehouses.FindLocationCodesAsync(
            tenantId, [.. handlingUnits.Select(unit => new LocationId(unit.CurrentLocationId)).Distinct()], cancellationToken);
        var variants = (await catalog.GetVariantsAsync(
                tenantId, [.. contents.Select(content => content.VariantId).Distinct()], cancellationToken))
            .ToDictionary(variant => variant.VariantId);
        var lotRows = await lots.GetManyAsync(
            tenantId, [.. contents.Where(content => content.LotId is not null).Select(content => content.LotId!.Value).Distinct()], cancellationToken);
        var unitIds = handlingUnits.Select(unit => unit.Id).ToList();
        var putaways = await tasks.FindOpenHandlingUnitPutawaysAsync(tenantId, unitIds, cancellationToken);
        var openIncidents = await incidents.ListOpenReceivingIdsByHandlingUnitAsync(tenantId, unitIds, cancellationToken);
        var serials = (await serialUnits.ListInHandlingUnitsAsync(tenantId, unitIds, cancellationToken))
            .ToLookup(serial => (serial.HandlingUnitId, serial.VariantId, serial.Status));

        return
        [
            .. handlingUnits.Select(unit =>
            {
                var fromReceipt = unit.SourceType == HandlingUnitSources.Receipt && receiptOrigin is not null && unit.SourceId == receiptOrigin.ReceiptId
                    ? receiptOrigin
                    : null;
                return new HandlingUnitDto(
                    unit.Id,
                    unit.Code,
                    unit.Kind.ToString(),
                    unit.Status.ToString(),
                    unit.WarehouseId,
                    unit.CurrentLocationId,
                    codes.GetValueOrDefault(new LocationId(unit.CurrentLocationId)) ?? string.Empty,
                    unit.OwnerId,
                    unit.SourceType == HandlingUnitSources.OutboundOrder ? unit.SourceId : null,
                    unit.SourceType == HandlingUnitSources.OutboundOrder ? orderNumber : null,
                    [
                        .. contents
                            .Where(content => content.HandlingUnitId == unit.Id)
                            .OrderBy(content => variants.GetValueOrDefault(content.VariantId)?.Code, StringComparer.Ordinal)
                            .ThenBy(content => content.LotId)
                            .ThenBy(content => content.Status)
                            .Select(content => new HandlingUnitContentDto(
                                content.VariantId,
                                variants.GetValueOrDefault(content.VariantId)?.Code ?? string.Empty,
                                variants.GetValueOrDefault(content.VariantId)?.ProductName ?? string.Empty,
                                content.LotId,
                                content.LotId is { } lotId ? lotRows.GetValueOrDefault(lotId)?.Code : null,
                                content.Quantity,
                                content.Status.ToString(),
                                // Serie y lote no se combinan: las series de un renglón con lote no existen.
                                content.LotId is null
                                    ? [.. serials[((Guid?)unit.Id, content.VariantId, content.Status)]
                                        .Select(serial => serial.Serial)
                                        .Order(StringComparer.Ordinal)]
                                    : [])),
                    ],
                    unit.Version,
                    unit.SourceType,
                    unit.SourceType == HandlingUnitSources.Receipt ? unit.SourceId : null,
                    fromReceipt?.InboundDocumentId,
                    fromReceipt?.PurchaseOrderNumber,
                    putaways.GetValueOrDefault(unit.Id)?.TaskId,
                    putaways.GetValueOrDefault(unit.Id)?.Number,
                    openIncidents.GetValueOrDefault(unit.Id)?.Count ?? 0);
            }),
        ];
    }
}

/// <summary>Los orígenes de una placa (<c>handling_units.source_type</c>), por nombre.</summary>
public static class HandlingUnitSources
{
    public const string OutboundOrder = "OutboundOrder";

    /// <summary>T3b §5.1: la placa que armó una recepción; <c>source_id</c> es la recepción.</summary>
    public const string Receipt = HandlingUnit.ReceiptSource;
}
