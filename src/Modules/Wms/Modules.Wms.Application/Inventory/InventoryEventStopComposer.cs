using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Arma los DTO de las detenciones de eventos de inventario (spec 2026-11-28 §4): la fila, las líneas del evento que no se
/// aplicó y la historia de acciones sobre el mismo mensaje. Los nombres (de la variante y de quien resolvió) se leen en lote, una
/// vez por página o por detalle.</summary>
public sealed class InventoryEventStopComposer(
    IInventoryEventStops stops,
    IWmsCatalogReader catalog,
    IVariantProfileRepository profiles,
    IWmsMemberDirectory members)
{
    public async Task<IReadOnlyList<InventoryEventStopSummaryDto>> SummariesAsync(
        IReadOnlyCollection<InventoryEventStop> page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);

        var names = await ResolverNamesAsync(page.FirstOrDefault()?.TenantId, page.Select(stop => stop.ResolvedByMemberId), cancellationToken);
        return [.. page.Select(stop => new InventoryEventStopSummaryDto(
            stop.Id,
            stop.DocumentType,
            stop.DocumentId,
            stop.EventName,
            stop.Attempts,
            stop.ErrorType,
            stop.ErrorMessage,
            stop.StoppedAt,
            stop.Status.ToString(),
            stop.ResolvedAt,
            stop.ResolvedByMemberId,
            NameOf(names, stop.ResolvedByMemberId),
            stop.ResolutionReason))];
    }

    public async Task<InventoryEventStopDto> ComposeAsync(InventoryEventStop stop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stop);

        var payload = await stops.FindPayloadAsync(stop.MessageId, cancellationToken);
        IReadOnlyList<InventoryEventLine> payloadLines = payload is not null
            && InventoryEventPayloads.TryParse(payload.EventName, payload.PayloadJson, out var parsed)
            ? [.. parsed.Lines]
            : [];
        var history = await stops.HistoryAsync(stop.TenantId, stop.MessageId, cancellationToken);

        var variantIds = payloadLines.Where(line => line.VariantId is not null).Select(line => line.VariantId!.Value).Distinct().ToList();
        var snapshots = variantIds.Count == 0
            ? []
            : (await catalog.GetVariantsAsync(stop.TenantId, variantIds, cancellationToken)).ToDictionary(snapshot => snapshot.VariantId);
        var baseUoms = variantIds.Count == 0
            ? []
            : (await profiles.ListAsync(stop.TenantId, variantIds, cancellationToken)).ToDictionary(profile => profile.VariantId, profile => profile.BaseUom.Value);
        var names = await ResolverNamesAsync(stop.TenantId, history.Select(entry => entry.ResolvedByMemberId).Append(stop.ResolvedByMemberId), cancellationToken);

        return new InventoryEventStopDto(
            stop.Id,
            stop.DocumentType,
            stop.DocumentId,
            stop.EventName,
            stop.Attempts,
            stop.ErrorType,
            stop.ErrorMessage,
            stop.StoppedAt,
            stop.Status.ToString(),
            stop.ResolvedAt,
            stop.ResolvedByMemberId,
            NameOf(names, stop.ResolvedByMemberId),
            stop.ResolutionReason,
            [.. payloadLines.Select(line => new InventoryEventStopLineDto(
                line.LineId,
                line.VariantId,
                line.Quantity,
                line.VariantId is { } id ? snapshots.GetValueOrDefault(id)?.ProductName ?? string.Empty : string.Empty,
                line.VariantId is { } code ? snapshots.GetValueOrDefault(code)?.Code ?? string.Empty : string.Empty,
                line.VariantId is { } uom ? baseUoms.GetValueOrDefault(uom) ?? WmsDefaults.BaseUom : WmsDefaults.BaseUom))],
            [.. history.Select(entry => new InventoryEventStopHistoryDto(
                entry.Id,
                entry.StoppedAt,
                entry.Attempts,
                entry.Status.ToString(),
                entry.ResolvedAt,
                entry.ResolvedByMemberId,
                NameOf(names, entry.ResolvedByMemberId),
                entry.ResolutionReason))]);
    }

    public static InventoryEventNotAppliedDto NotApplied(InventoryEventStopDto detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        return new InventoryEventNotAppliedDto(detail.DocumentType, detail.DocumentId, detail.EventName, detail.Lines);
    }

    // Una sola lectura del directorio; sin nadie que nombrar no lo toca. La membresía sin nombre ni correo no viene y queda en null.
    private async Task<IReadOnlyDictionary<Guid, string>> ResolverNamesAsync(
        Guid? tenantId, IEnumerable<Guid?> memberIds, CancellationToken cancellationToken)
    {
        var ids = memberIds.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        return tenantId is null || ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(tenantId.Value, ids, cancellationToken);
    }

    private static string? NameOf(IReadOnlyDictionary<Guid, string> names, Guid? memberId) =>
        memberId is { } id ? names.GetValueOrDefault(id) : null;
}
