using Microsoft.Extensions.Logging;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;

namespace Modules.Wms.Infrastructure.Workers;

/// <summary>Un lote de la pasada: cuántas filas tomó (<see cref="TaskLeaseSweep.BatchSize"/> quiere decir que puede haber más), cuántas venció
/// y la última, que es el cursor del lote siguiente.</summary>
internal sealed record TaskLeaseBatch(int Locked, int Expired, RenewableTaskLease? Last);

/// <summary>
/// Spec 2026-12-01 §4.2 y §4.9: una pasada del barrido de reclamos, sin hosting (lo prueban las unitarias con dobles). La app ya no late: el
/// reclamo de quien está vivo (conectado al hub y no <c>Paused</c> ni <c>OffShift</c>; sin fila de disponibilidad cuenta como trabajando,
/// porque la app vieja no la tiene) se renueva antes de vencer, y sólo se vence el de quien no lo está y ya pasó su plazo. El de quien no está
/// vivo y todavía no vence no se toca: vence a su hora (la que fijó el hub al desconectarse, la última confirmación o la pausa). Una falla al
/// preguntar la presencia deja ese tenant sin vencer ni renovar en esta pasada: vencer el reclamo de alguien que quizá trabaja es peor que
/// vencerlo una pasada tarde. Guarda por <see cref="IWmsUnitOfWork"/>, así que lo en vivo sale solo.
/// </summary>
internal sealed partial class TaskLeaseSweep(
    IWarehouseTaskRepository tasks,
    IOperatorAvailabilityRepository availability,
    IWmsOperatorReachability reachability,
    IWmsUnitOfWork unitOfWork,
    ILogger<TaskLeaseSweep> logger)
{
    public const int BatchSize = 100;

    /// <summary>Cuánto antes de vencer se renueva el reclamo de un conectado: con pasadas de 60 s y la ventana de 90 s de la presencia, el
    /// lease nunca llega a vencer con el operario conectado.</summary>
    public static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(5);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms task lease sweep could not ask the presence of tenant {TenantId}; its claims are neither renewed nor expired in this pass.")]
    private static partial void LogPresenceFailed(ILogger logger, Guid tenantId, Exception exception);

    /// <summary>Un lote en una transacción, después de <paramref name="after"/>.</summary>
    public async Task<TaskLeaseBatch> SweepBatchAsync(DateTimeOffset now, RenewableTaskLease? after, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var leases = await tasks.LockRenewableAsync(now, RenewalMargin, after, BatchSize, cancellationToken);
        if (leases.Count == 0)
        {
            return new TaskLeaseBatch(0, 0, null);
        }

        var expired = 0;
        var changed = false;
        foreach (var tenant in leases.GroupBy(lease => lease.TenantId))
        {
            var members = tenant.Select(lease => lease.ClaimedByMemberId).Distinct().ToList();
            IReadOnlySet<Guid> connected;
            try
            {
                connected = await reachability.FindConnectedAsync(tenant.Key, members, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogPresenceFailed(logger, tenant.Key, exception);
                continue;
            }

            var rows = await availability.FindManyAsync(tenant.Key, members, cancellationToken);
            foreach (var lease in tenant)
            {
                var alive = connected.Contains(lease.ClaimedByMemberId)
                    && (!rows.TryGetValue(lease.ClaimedByMemberId, out var row) || row.State == OperatorAvailabilityState.Available);
                if (!alive && lease.LeaseExpiresAt >= now)
                {
                    continue;
                }

                var task = await tasks.GetAsync(lease.TenantId, lease.TaskId, cancellationToken);
                if (task is null)
                {
                    continue;
                }

                if (alive)
                {
                    changed |= task.ExtendLeaseTo(now);
                }
                else if (task.ExpireLease(now))
                {
                    expired++;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return new TaskLeaseBatch(leases.Count, expired, leases[^1]);
    }
}
