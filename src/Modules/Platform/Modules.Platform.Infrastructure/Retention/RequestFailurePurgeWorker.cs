using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Platform.Infrastructure.Persistence;

namespace Modules.Platform.Infrastructure.Retention;

/// <summary>Borra en lotes los fallos de petición (<c>platform.request_failures</c>) con más de <see cref="RetentionDays"/> días,
/// de todos los tenants y también los que no tienen tenant, una vez al día. Guardan la excepción entera y el path enmascarado: sin
/// este corte la tabla crece sin límite. Tarjeta fuV7Sk3V.</summary>
internal sealed partial class RequestFailurePurgeWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<RequestFailurePurgeWorker> logger) : BackgroundService
{
    internal const int BatchSize = 1000;
    internal const int IntervalHours = 24;

    // La fijó el owner (2026-12-11, tarjeta fuV7Sk3V) y no es configurable. No es la ventana de la purga manual por tenant
    // (PurgeRequestFailuresHandler.RetentionDays, 7 días): conviven, y no se unifican.
    internal const int RetentionDays = 15;

    [LoggerMessage(Level = LogLevel.Information, Message = "Request failure purge deleted {Deleted} rows older than {Days} days.")]
    private static partial void LogPurged(ILogger logger, int deleted, int days);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request failure purge failed; it runs again on the next interval.")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(IntervalHours));
        do
        {
            try
            {
                await Task.Yield();
                await DrainAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Una pasada completa, lote por lote hasta que un lote sale incompleto: internal para las pruebas.</summary>
    internal async Task DrainAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        int deleted;
        do
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var cutoff = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow.AddDays(-RetentionDays);
            // ORDER BY occurred_at (no id): con el índice por fecha, Postgres recorre el índice en orden y para a las
            // BatchSize filas, en vez de ordenar todas las filas viejas de la primera pasada.
            deleted = await dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM platform.request_failures
                WHERE id IN (SELECT id FROM platform.request_failures WHERE occurred_at < {cutoff} ORDER BY occurred_at LIMIT {BatchSize})
                """, cancellationToken);
            total += deleted;
        }
        while (deleted == BatchSize);

        LogPurged(logger, total, RetentionDays);
    }
}
