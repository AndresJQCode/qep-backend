using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Una línea del contenido de una placa: variante, lote y cantidad en unidad base.</summary>
public sealed record HandlingUnitContentDto(Guid VariantId, string Code, string Name, Guid? LotId, string? LotCode, decimal Quantity);

/// <summary>
/// La placa (spec T7 §6.3; «Placa» para la persona, <c>HandlingUnit</c> en el contrato). BFF: <c>Contents</c> viaja completo porque la etiqueta,
/// la pantalla de empaque y la de despacho lo dibujan sin pedir el saldo, y <c>LocationCode</c> y <c>OrderNumber</c> evitan otra lectura. Sin saldo
/// (una <c>Closed</c>), <c>Contents</c> va vacío.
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
    long Version);

/// <summary>Arma los <see cref="HandlingUnitDto"/>: el contenido sale del ledger, los códigos de las ubicaciones, el producto de Catalog y el
/// código del lote de los lotes.</summary>
public sealed class HandlingUnitDtoComposer(
    IHandlingUnitRepository units,
    IWarehouseRepository warehouses,
    IWmsCatalogReader catalog,
    ILotRepository lots)
{
    public async Task<IReadOnlyList<HandlingUnitDto>> ComposeAsync(
        Guid tenantId, IReadOnlyList<HandlingUnit> handlingUnits, string? orderNumber, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handlingUnits);
        if (handlingUnits.Count == 0)
        {
            return [];
        }

        var contents = await units.ListContentsAsync(tenantId, [.. handlingUnits.Select(unit => unit.Id)], cancellationToken);
        var codes = await warehouses.FindLocationCodesAsync(
            tenantId, [.. handlingUnits.Select(unit => new LocationId(unit.CurrentLocationId)).Distinct()], cancellationToken);
        var variants = (await catalog.GetVariantsAsync(
                tenantId, [.. contents.Select(content => content.VariantId).Distinct()], cancellationToken))
            .ToDictionary(variant => variant.VariantId);
        var lotRows = await lots.GetManyAsync(
            tenantId, [.. contents.Where(content => content.LotId is not null).Select(content => content.LotId!.Value).Distinct()], cancellationToken);

        return
        [
            .. handlingUnits.Select(unit => new HandlingUnitDto(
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
                        .Select(content => new HandlingUnitContentDto(
                            content.VariantId,
                            variants.GetValueOrDefault(content.VariantId)?.Code ?? string.Empty,
                            variants.GetValueOrDefault(content.VariantId)?.ProductName ?? string.Empty,
                            content.LotId,
                            content.LotId is { } lotId ? lotRows.GetValueOrDefault(lotId)?.Code : null,
                            content.Quantity)),
                ],
                unit.Version)),
        ];
    }
}

/// <summary>Los orígenes de una placa (<c>handling_units.source_type</c>), por nombre.</summary>
public static class HandlingUnitSources
{
    public const string OutboundOrder = "OutboundOrder";
}
