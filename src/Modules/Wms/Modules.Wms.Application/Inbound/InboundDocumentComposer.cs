using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Arma la ficha del documento de entrada (BFF). Las lecturas van a la base: lo que la transacción acaba de crear tiene que
/// estar enviado (<see cref="IWmsUnitOfWork.FlushAsync"/>) antes de componer. «Contado en curso» sale de los conteos de la recepción
/// <c>Counting</c> y nunca de las cantidades del documento (spec T3a §10b.12).</summary>
public sealed class InboundDocumentComposer(
    IReceiptRepository receipts,
    IVariantProfileRepository profiles,
    IIdentifierRepository identifiers)
{
    public async Task<InboundDocumentDto> ComposeAsync(InboundDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        var lines = await ComposeLinesAsync(document, cancellationToken);
        var history = (await receipts.ListByDocumentAsync(document.TenantId, document.Id, cancellationToken))
            .OrderBy(receipt => receipt.StartedAt)
            .ThenBy(receipt => receipt.Id)
            .ToList();
        return new InboundDocumentDto(
            document.Id,
            document.SourceType,
            document.SourceId,
            document.SourceNumber,
            document.SupplierName,
            document.WarehouseId,
            document.Status.ToString(),
            document.OpenedBy,
            document.OpenedAt,
            document.ClosedBy,
            document.ClosedAt,
            document.Version,
            history.FirstOrDefault(receipt => receipt.Status == ReceiptStatus.Counting)?.Id,
            lines,
            [.. history.Select(ToSummary)]);
    }

    public async Task<IReadOnlyList<InboundLineDto>> ComposeLinesAsync(InboundDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        var counting = await receipts.SumCountingByLineAsync(document.TenantId, document.Id, cancellationToken);
        var variantIds = document.Lines.Where(line => line.VariantId is not null).Select(line => line.VariantId!.Value).Distinct().ToList();
        var stored = variantIds.Count == 0
            ? new Dictionary<Guid, VariantLogisticsProfile>()
            : (await profiles.ListAsync(document.TenantId, variantIds, cancellationToken)).ToDictionary(profile => profile.VariantId);
        var barcodes = new Dictionary<Guid, IReadOnlyList<string>>();
        foreach (var variantId in variantIds)
        {
            barcodes[variantId] =
            [
                .. (await identifiers.ListByTargetAsync(document.TenantId, variantId, cancellationToken))
                    .Where(identifier => identifier.Kind == IdentifierKind.Variant)
                    .OrderByDescending(identifier => identifier.IsPrimary)
                    .ThenBy(identifier => identifier.Value, StringComparer.Ordinal)
                    .Select(identifier => identifier.Value),
            ];
        }

        return
        [
            .. document.Lines.OrderBy(line => line.Position).Select(line =>
            {
                VariantLogisticsProfile? profile = null;
                if (line.VariantId is { } variantId)
                {
                    stored.TryGetValue(variantId, out profile);
                }

                return new InboundLineDto(
                    line.SourceLineId,
                    line.VariantId,
                    line.Code,
                    line.Name,
                    line.Position,
                    line.ExpectedQty,
                    line.ReceivedQty,
                    line.QuarantinedQty,
                    line.DamagedQty,
                    counting.GetValueOrDefault(line.SourceLineId),
                    line.ShortfallQty,
                    line.VariantId is { } id && barcodes.TryGetValue(id, out var codes) ? codes : [],
                    profile?.Tracking.ToString(),
                    profile?.TracksExpiry ?? false,
                    profile?.BaseUom.Value,
                    profile?.BaseUomPrecision);
            }),
        ];
    }

    public static ReceiptSummaryDto ToSummary(Receipt receipt) =>
        new(receipt.Id, receipt.Status.ToString(), receipt.StartedBy, receipt.StartedAt, receipt.ConfirmedBy, receipt.ConfirmedAt, receipt.Version);
}
