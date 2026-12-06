using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Arma <see cref="ReceiptDto"/>: las líneas del documento y los conteos sumados por clave, con lo del operario que pregunta
/// aparte (<c>Mine</c>), y las placas de la recepción (T3b). Lee de la base: lo que la transacción acaba de crear tiene que estar enviado
/// antes de componer.</summary>
public sealed class ReceiptComposer(
    IReceiptRepository receipts,
    InboundDocumentComposer documentComposer,
    WmsCaller caller,
    IHandlingUnitRepository units)
{
    public async Task<ReceiptDto> ComposeAsync(Receipt receipt, InboundDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(document);

        var member = await caller.FindAsync(receipt.TenantId, cancellationToken);
        var counts = await receipts.ListCountsAsync(receipt.TenantId, receipt.Id, cancellationToken);
        var handlingUnits = await ListHandlingUnitsAsync(units, receipt.TenantId, receipt.Id, cancellationToken);
        var codes = handlingUnits.ToDictionary(unit => unit.Id, unit => unit.Code);
        var positions = document.Lines.ToDictionary(line => line.SourceLineId, line => line.Position);
        var serials = ReceiptSerials.Net(counts.Select(count => count.ToCounted()));
        var keys = counts
            .GroupBy(count => count.Key)
            .Select(group => new ReceiptKeyDto(
                group.Key.VariantId,
                group.Key.SourceLineId,
                group.Key.LotCode,
                group.Key.ExpiresOn,
                group.Key.Condition.ToString(),
                group.Key.LotUnknown,
                group.Sum(count => count.Delta),
                group.Where(count => count.CountedBy == member).Sum(count => count.Delta),
                group.Key.HandlingUnitId,
                group.Key.HandlingUnitId is { } unitId ? codes.GetValueOrDefault(unitId) : null,
                serials.GetValueOrDefault(group.Key) ?? []))
            .OrderBy(key => key.SourceLineId is { } id && positions.TryGetValue(id, out var position) ? position : int.MaxValue)
            .ThenBy(key => key.VariantId)
            .ThenBy(key => key.LotCode, StringComparer.Ordinal)
            .ThenBy(key => key.ExpiresOn)
            .ThenBy(key => key.Condition, StringComparer.Ordinal)
            .ThenBy(key => key.LotUnknown)
            .ThenBy(key => key.HandlingUnitId is not null)
            .ThenBy(key => key.HandlingUnitId)
            .ToList();
        return new ReceiptDto(
            receipt.Id,
            receipt.InboundDocumentId,
            receipt.Status.ToString(),
            receipt.Version,
            receipt.StartedBy,
            receipt.StartedAt,
            receipt.ConfirmedBy,
            receipt.ConfirmedAt,
            await documentComposer.ComposeLinesAsync(document, cancellationToken),
            keys,
            [.. handlingUnits.Select(ToDto)]);
    }

    /// <summary>Las placas que se abrieron en la recepción, por creación.</summary>
    public static Task<IReadOnlyList<HandlingUnit>> ListHandlingUnitsAsync(
        IHandlingUnitRepository units, Guid tenantId, Guid receiptId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(units);
        return units.ListBySourceAsync(tenantId, HandlingUnitSources.Receipt, receiptId, cancellationToken);
    }

    public static ReceiptHandlingUnitDto ToDto(HandlingUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return new(unit.Id, unit.Code, unit.Kind.ToString(), unit.Status.ToString());
    }
}
