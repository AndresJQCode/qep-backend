using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Arma los DTO de las detenciones de eventos de inventario (spec 2026-11-28 §4): la fila, las líneas del evento que no se
/// aplicó y la historia de acciones sobre el mismo mensaje.</summary>
public sealed class InventoryEventStopComposer(IInventoryEventStops stops)
{
    public static InventoryEventStopSummaryDto Summary(InventoryEventStop stop)
    {
        ArgumentNullException.ThrowIfNull(stop);

        return new InventoryEventStopSummaryDto(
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
            stop.ResolutionReason);
    }

    public async Task<InventoryEventStopDto> ComposeAsync(InventoryEventStop stop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stop);

        var payload = await stops.FindPayloadAsync(stop.MessageId, cancellationToken);
        IReadOnlyList<InventoryEventStopLineDto> lines = payload is not null
            && InventoryEventPayloads.TryParse(payload.EventName, payload.PayloadJson, out var parsed)
            ? [.. parsed.Lines.Select(line => new InventoryEventStopLineDto(line.LineId, line.VariantId, line.Quantity))]
            : [];
        var history = await stops.HistoryAsync(stop.TenantId, stop.MessageId, cancellationToken);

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
            stop.ResolutionReason,
            lines,
            [.. history.Select(entry => new InventoryEventStopHistoryDto(
                entry.Id, entry.StoppedAt, entry.Attempts, entry.Status.ToString(), entry.ResolvedAt, entry.ResolvedByMemberId, entry.ResolutionReason))]);
    }

    public static InventoryEventNotAppliedDto NotApplied(InventoryEventStopDto detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        return new InventoryEventNotAppliedDto(detail.DocumentType, detail.DocumentId, detail.EventName, detail.Lines);
    }
}
