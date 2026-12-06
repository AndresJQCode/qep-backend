using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.Infrastructure.Retention;

/// <summary>
/// Spec 2026-12-05 §5 (D-10): borra la IP del navegador de los pedidos que entraron hace más de <see cref="OrderBrowserIpPurgeProcessor.RetentionDays"/>
/// días. <c>internal</c>, como <c>IQuotationExpirationProcessor</c>: es mecanismo de infraestructura, y las pruebas de integración
/// lo llaman directo (<c>InternalsVisibleTo</c>) para no depender del temporizador del worker.
/// </summary>
internal interface IOrderBrowserIpPurgeProcessor
{
    /// <summary>Una pasada completa, lote por lote hasta que un lote sale incompleto. Devuelve cuántos pedidos limpió.</summary>
    Task<int> PurgeAsync(CancellationToken cancellationToken);
}

/// <summary>
/// El mecanismo de <c>WebhookPurgeWorker</c> (Messaging): corte de edad, lotes de <see cref="BatchSize"/>, repetir hasta que un
/// lote salga incompleto.
/// <list type="bullet">
/// <item>Por <c>converted_at</c>, no por <c>order_date</c>: es el instante en que el pedido entró (para Shopify, cuando se capturó
/// la IP) y nadie lo edita; la fecha del pedido la cambia el asesor.</item>
/// <item>No sube <c>version</c> ni <c>updated_at</c> y no deja historial ni auditoría: no es una edición del pedido, y subir la
/// versión le daría un 412 a quien lo esté editando. El <c>UPDATE</c> de EF de una edición concurrente sólo escribe las columnas
/// que cambió, así que no revive la IP.</item>
/// <item>Dos réplicas dan lo mismo: poner <c>NULL</c> lo que ya es <c>NULL</c> no encuentra filas.</item>
/// </list>
/// </summary>
internal sealed partial class OrderBrowserIpPurgeProcessor(
    QuotationsDbContext dbContext,
    IClock clock,
    ILogger<OrderBrowserIpPurgeProcessor> logger) : IOrderBrowserIpPurgeProcessor
{
    /// <summary>La ventana la fijó el owner (D-10) y no es configurable, como <c>PurgeRequestFailuresHandler.RetentionDays</c>;
    /// el intervalo sí (<c>Quotations:BrowserIpPurgeIntervalHours</c>).</summary>
    internal const int RetentionDays = 180;

    internal const int BatchSize = 1000;

    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.UtcNow.AddDays(-RetentionDays);
        var total = 0;
        int cleared;
        do
        {
            cleared = await dbContext.Database.ExecuteSqlAsync(
                $"""
                UPDATE quotations.orders
                   SET browser_ip = NULL
                 WHERE id IN (SELECT id FROM quotations.orders
                               WHERE browser_ip IS NOT NULL AND converted_at < {cutoff}
                               ORDER BY id LIMIT {BatchSize})
                """,
                cancellationToken);
            total += cleared;
        }
        while (cleared == BatchSize);

        // Sólo el conteo: nunca una IP.
        LogPurged(logger, total, RetentionDays);
        return total;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Order browser IP purge cleared {Cleared} orders converted more than {Days} days ago.")]
    private static partial void LogPurged(ILogger logger, int cleared, int days);
}
