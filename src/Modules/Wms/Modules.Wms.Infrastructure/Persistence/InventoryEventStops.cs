using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Messaging;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// La bandeja de eventos de inventario detenidos (spec 2026-11-28). Las lecturas son consultas de EF sobre
/// <c>wms.inventory_event_stops</c>; reintentar y descartar tocan el inbox del consumidor <c>wms.inventory-events</c> con SQL propio,
/// porque sólo Infrastructure conoce el consumidor y la forma de su reclamo.
/// </summary>
internal sealed class InventoryEventStops(WmsDbContext dbContext) : IInventoryEventStops
{
    public Task<InventoryEventStop?> FindAsync(Guid tenantId, Guid stopId, CancellationToken cancellationToken) =>
        dbContext.InventoryEventStops.FirstOrDefaultAsync(stop => stop.TenantId == tenantId && stop.Id == stopId, cancellationToken);

    public async Task<InventoryEventStopPage> ListAsync(
        Guid tenantId, InventoryEventStopStatus? status, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.InventoryEventStops.AsNoTracking().Where(stop => stop.TenantId == tenantId);
        if (status is { } wanted)
        {
            query = query.Where(stop => stop.Status == wanted);
        }

        var total = await query.CountAsync(cancellationToken);
        // Las que esperan a alguien primero; dentro de cada grupo, la más reciente primero.
        var items = await query
            .OrderBy(stop => stop.Status == InventoryEventStopStatus.Stopped ? 0 : 1)
            .ThenByDescending(stop => stop.StoppedAt)
            .ThenBy(stop => stop.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new InventoryEventStopPage(items, total);
    }

    public async Task<InventoryEventStopCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var byStatus = await dbContext.InventoryEventStops
            .AsNoTracking()
            .Where(stop => stop.TenantId == tenantId)
            .GroupBy(stop => stop.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        int Of(InventoryEventStopStatus status) => byStatus.Where(row => row.Status == status).Select(row => row.Count).FirstOrDefault();

        return new InventoryEventStopCounts(
            Of(InventoryEventStopStatus.Stopped), Of(InventoryEventStopStatus.Retried), Of(InventoryEventStopStatus.Discarded));
    }

    public async Task<IReadOnlyList<InventoryEventStop>> HistoryAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken) =>
        await dbContext.InventoryEventStops
            .AsNoTracking()
            .Where(stop => stop.TenantId == tenantId && stop.MessageId == messageId)
            .OrderBy(stop => stop.StoppedAt)
            .ThenBy(stop => stop.Id)
            .ToListAsync(cancellationToken);

    public async Task<InventoryEventPayload?> FindPayloadAsync(Guid messageId, CancellationToken cancellationToken) =>
        await dbContext.Outbox
            .AsNoTracking()
            .Where(message => message.Id == messageId)
            .Select(message => new InventoryEventPayload(message.EventName, message.PayloadJson, message.OccurredAt))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task ReleaseMessageAsync(Guid messageId, DateTimeOffset now, CancellationToken cancellationToken) =>
        // Cero intentos y reclamable ya (un segundo atrás: el lote compara con <, y los relojes de dos réplicas no coinciden). Sólo si
        // no se terminó: un mensaje procesado no vuelve.
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE wms.inbox_messages SET attempts = 0, claimed_until = {now - TimeSpan.FromSeconds(1)}
            WHERE consumer = {WmsInventoryEventsProcessor.Consumer} AND message_id = {messageId} AND processed_at IS NULL
            """,
            cancellationToken);

    public async Task DiscardMessageAsync(Guid messageId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE wms.inbox_messages SET processed_at = {now}
            WHERE consumer = {WmsInventoryEventsProcessor.Consumer} AND message_id = {messageId} AND processed_at IS NULL
            """,
            cancellationToken);
}
