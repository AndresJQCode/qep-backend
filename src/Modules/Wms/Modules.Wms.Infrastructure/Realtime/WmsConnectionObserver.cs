using BuildingBlocks.Application.Realtime;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>
/// Spec 2026-11-30 §6.1 (R3): la señal del operario sin polling ni latido HTTP. El hub global avisa al conectar y al cerrar la última
/// conexión del pod; las dos son señal (la segunda es «lo vimos por última vez a esta hora»): se fija <c>signal_seen_at</c> y se limpia
/// <c>signal_lost_at</c>, <b>sólo</b> en filas en turno. Un miembro sin fila (la consola) cuesta una lectura y nada más. Guarda por
/// <see cref="IWmsUnitOfWork"/>, así que recuperar la señal avisa al tablero de su bodega como cualquier otro cambio. No sube la versión: un
/// <c>PUT /me/availability</c> a la vez gana con su token y esta escritura se pierde (el hub la registra y sigue; el <c>PUT</c> también es
/// señal). Recuperar la señal despierta al motor (R4) por el despertador de la unidad de trabajo.
/// <para>Revisión I-2: la fila se toma con <c>FOR UPDATE</c> en una transacción propia, sin el candado <c>task-member:{id}</c>: así espera al
/// barrido que la tiene y ve su <c>signal_lost_at</c>, y no se queda detrás de un <c>next</c> largo del mismo operario. Sólo bloquea esa fila,
/// y ni el barrido ni el motor esperan a otra cosa con ella tomada: no hay ciclo con operario → fila → tarea.</para>
/// </summary>
internal sealed class WmsConnectionObserver(IOperatorAvailabilityRepository availability, IWmsUnitOfWork unitOfWork)
    : IAppMemberConnectionObserver
{
    public Task OnConnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken) =>
        StampAsync(tenantId, memberId, at, cancellationToken);

    public Task OnDisconnectedAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken) =>
        StampAsync(tenantId, memberId, at, cancellationToken);

    // Los dos observadores comparten el scope del hub, y por tanto el DbContext. Si éste falla, lo que dejó rastreado se suelta antes de
    // relanzar: si no, el siguiente observador lo guardaría en su propio SaveChanges. Es más chico que un scope por observador.
    private async Task StampAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        try
        {
            await StampCoreAsync(tenantId, memberId, at, cancellationToken);
        }
        catch
        {
            unitOfWork.DiscardPendingChanges();
            throw;
        }
    }

    private async Task StampCoreAsync(Guid tenantId, Guid memberId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var row = await availability.LockForUpdateAsync(tenantId, memberId, cancellationToken);
        if (row is null || row.State == OperatorAvailabilityState.OffShift)
        {
            return;
        }

        row.SeeSignal(at);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
