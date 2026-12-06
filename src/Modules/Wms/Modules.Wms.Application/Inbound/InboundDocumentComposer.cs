using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Arma la ficha del documento de entrada (BFF). Las lecturas van a la base: lo que la transacción acaba de crear tiene que
/// estar enviado (<see cref="IWmsUnitOfWork.FlushAsync"/>) antes de componer. «Contado en curso» sale de los conteos de la recepción
/// <c>Counting</c> y nunca de las cantidades del documento (spec T3a §10b.12).</summary>
public sealed class InboundDocumentComposer(
    IReceiptRepository receipts,
    IVariantProfileRepository profiles,
    IIdentifierRepository identifiers,
    IIncidentRepository incidents,
    IWmsMemberDirectory members,
    IHandlingUnitRepository units)
{
    /// <summary>Los tipos de novedad que, abiertos (<c>Open</c> o <c>InReview</c>), impiden cerrar el documento
    /// (<c>wms.inbound.pending_incidents</c>, spec T3a §12 B3). <c>close</c> y <c>PendingIncidentCount</c> leen esta misma lista.</summary>
    public static IReadOnlyCollection<IncidentType> PendingIncidentTypes { get; } = [IncidentType.LotMissing, IncidentType.LateCount];

    public async Task<InboundDocumentDto> ComposeAsync(InboundDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        var lines = await ComposeLinesAsync(document, cancellationToken);
        var history = (await receipts.ListByDocumentAsync(document.TenantId, document.Id, cancellationToken))
            .OrderBy(receipt => receipt.StartedAt)
            .ThenBy(receipt => receipt.Id)
            .ToList();
        var memberIds = history.Select(receipt => receipt.StartedBy)
            .Concat(history.Where(receipt => receipt.ConfirmedBy is not null).Select(receipt => receipt.ConfirmedBy!.Value))
            .Distinct()
            .ToList();
        var names = memberIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(document.TenantId, memberIds, cancellationToken);
        var pending = await incidents.CountOpenByInboundAsync(document.TenantId, document.Id, PendingIncidentTypes, cancellationToken);
        var unitCounts = await units.CountBySourceAsync(
            document.TenantId, HandlingUnitSources.Receipt, [.. history.Select(receipt => receipt.Id)], cancellationToken);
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
            [.. history.Select(receipt => ToSummary(receipt, names, unitCounts.GetValueOrDefault(receipt.Id)))],
            pending);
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

    private static ReceiptSummaryDto ToSummary(Receipt receipt, IReadOnlyDictionary<Guid, string> names, int handlingUnitCount) =>
        new(
            receipt.Id,
            receipt.Status.ToString(),
            receipt.StartedBy,
            receipt.StartedAt,
            receipt.ConfirmedBy,
            receipt.ConfirmedAt,
            receipt.Version,
            names.GetValueOrDefault(receipt.StartedBy),
            receipt.ConfirmedBy is { } confirmedBy ? names.GetValueOrDefault(confirmedBy) : null,
            handlingUnitCount);
}
