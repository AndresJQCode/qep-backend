using Microsoft.Extensions.Logging;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Workers;

/// <summary>
/// Spec 2026-11-30 §6.3 (R3): una pasada del barrido de señal, sin hosting (lo prueban las unitarias con dobles). Toma un lote de operarios en
/// turno sin señal desde hace más que el umbral de su tenant y le pregunta al hub, por tenant, quién está conectado: al conectado le corre la
/// marca (una conexión larga no «late»: sin esto se volvería a mirar en cada pasada), al resto lo deja «Sin señal». Una falla al preguntar
/// cuenta como «conectado» (al revés que el push): marcar sin señal a alguien conectado le quita trabajo, que es peor que tardar en marcarlo.
/// Guarda por <see cref="IWmsUnitOfWork"/>, así que el tablero de cada bodega se entera. Soltar la oferta pendiente llega con R4.
/// </summary>
internal sealed partial class OperatorSignalSweep(
    IOperatorAvailabilityRepository availability,
    IWmsOperatorReachability reachability,
    IWmsUnitOfWork unitOfWork,
    ILogger<OperatorSignalSweep> logger)
{
    public const int BatchSize = 100;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms signal sweep could not ask the presence of tenant {TenantId}; its operators count as connected.")]
    private static partial void LogPresenceFailed(ILogger logger, Guid tenantId, Exception exception);

    /// <summary>Un lote en una transacción. Devuelve cuántas filas tomó: <see cref="BatchSize"/> quiere decir que puede haber más.</summary>
    public async Task<int> SweepBatchAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var rows = await availability.LockSignalSweepAsync(now, BatchSize, cancellationToken);
        if (rows.Count == 0)
        {
            return 0;
        }

        foreach (var tenant in rows.GroupBy(row => row.TenantId))
        {
            var members = tenant.Select(row => row.MemberId).ToList();
            IReadOnlySet<Guid> connected;
            try
            {
                connected = await reachability.FindConnectedAsync(tenant.Key, members, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogPresenceFailed(logger, tenant.Key, exception);
                connected = members.ToHashSet();
            }

            foreach (var row in tenant)
            {
                if (connected.Contains(row.MemberId))
                {
                    row.SeeSignal(now);
                }
                else
                {
                    row.LoseSignal(now);
                }
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    /// <summary>Cuánto falta para la siguiente que vence (cero si ya venció); <c>null</c> si no hay nadie en turno con señal.</summary>
    public async Task<TimeSpan?> NextDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = await availability.NextSignalDueAsync(cancellationToken);
        return due is { } next ? (next > now ? next - now : TimeSpan.Zero) : null;
    }
}
