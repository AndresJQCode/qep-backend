using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Modules.Wms.Infrastructure.Persistence;

// Inventario básico: guarda de idempotencia y reclamo por consumidor. El reclamo, la espera de reintento y la marca de terminado son
// las sentencias de InboxClaims (BuildingBlocks.Infrastructure.Messaging, spec 2026-12-12): una fila con ProcessedAt en null es un
// mensaje reclamado y sin terminar; ClaimedUntil es hasta cuándo nadie lo vuelve a tomar (su espera antes del reintento) y Attempts
// cuenta los reclamos.
internal sealed class WmsInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}

/// <summary>
/// La parada de un mensaje del inventario. El reclamo, la espera de reintento y la marca viven en <see cref="InboxClaims"/>; la parada
/// se queda en Wms porque sólo tiene sentido con su lote por documento (y reintentar o descartarla escribe el inbox desde Wms), y el
/// spec 2026-12-12 prohíbe llevar reglas de un módulo a la base.
/// </summary>
internal static class WmsInboxClaims
{
    /// <summary>El reclamo de un mensaje detenido: un instante que no llega. <c>claimed_until &lt; now</c> nunca se cumple, así que
    /// <see cref="InboxClaims.TryClaimAsync{TInbox}"/> no lo reclama y el lote lo salta; <c>processed_at</c> sigue nulo, así que la puerta por documento
    /// lo cuenta como pendiente (spec 2026-11-28 §1). Una fecha y no <c>infinity</c>: EF no lee ese valor en un
    /// <c>DateTimeOffset</c>.</summary>
    public static readonly DateTimeOffset StoppedUntil = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Detiene el mensaje: deja de reclamarse y sigue frenando a su documento. Sólo si no se terminó.</summary>
    public static Task<int> StopAsync(WmsDbContext dbContext, string consumer, Guid messageId, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE wms.inbox_messages SET claimed_until = {StoppedUntil}
            WHERE consumer = {consumer} AND message_id = {messageId} AND processed_at IS NULL
            """,
            cancellationToken);
}
