using BuildingBlocks.Application.Realtime;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>
/// Spec 2026-12-01 §4.2: la app ya no late para mantener su reclamo. El hub global avisa al conectar y al cerrar la última conexión del pod, y
/// desde ese momento cuenta el plazo de la tarea en curso del miembro (<c>WarehouseTask.ExtendLeaseTo</c>, que nunca acorta). Mientras sigue
/// conectado lo renueva el barrido (<c>TaskLeaseSweep</c>), que pregunta la presencia compartida: si otro pod sigue con una conexión suya, el
/// plazo que fija este cierre lo corre el barrido. A quien está <c>Paused</c> u <c>OffShift</c> no lo toca: su plazo cuenta desde la pausa.
/// <para>Separado de <see cref="WmsConnectionObserver"/> para que una falla en uno no deshaga el otro (cada observador va en su propio
/// <c>try</c> en el hub). Toma sólo la tarea, con <c>SKIP LOCKED</c> y en transacción propia: si una confirmación o el barrido la tienen, se
/// salta (la confirmación ya renueva; el barrido la renovará o vencerá) y el hub no espera. Sin versión ni evento: no avisa a nadie.</para>
/// </summary>
internal sealed class WmsClaimConnectionObserver(
    IWarehouseTaskRepository tasks,
    IOperatorAvailabilityRepository availability,
    IWmsUnitOfWork unitOfWork)
    : IAppMemberConnectionObserver
{
    public Task OnConnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken) =>
        ExtendAsync(tenantId, memberId, at, cancellationToken);

    public Task OnDisconnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken) =>
        ExtendAsync(tenantId, memberId, at, cancellationToken);

    // Comparte scope (y DbContext) con WmsConnectionObserver: si falla, suelta lo rastreado antes de relanzar para no contaminar al otro.
    private async Task ExtendAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        try
        {
            await ExtendCoreAsync(tenantId, memberId, at, cancellationToken);
        }
        catch
        {
            unitOfWork.DiscardPendingChanges();
            throw;
        }
    }

    private async Task ExtendCoreAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (await tasks.LockInProgressOfMemberSkipLockedAsync(tenantId, memberId, cancellationToken) is not { } taskId)
        {
            return;
        }

        // Sin candado: sólo se lee, y esperar a la fila de disponibilidad con la tarea tomada invertiría el orden de wms.md.
        if (await availability.FindAsync(tenantId, memberId, cancellationToken) is { State: not OperatorAvailabilityState.Available })
        {
            return;
        }

        if ((await tasks.GetAsync(tenantId, taskId, cancellationToken))?.ExtendLeaseTo(at) == true)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
