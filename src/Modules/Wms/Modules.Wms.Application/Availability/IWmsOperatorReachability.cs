namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-11-30 §5.2.4 y §6.3 (R3): si a un operario se le puede llegar ahora. Wms no ve el hub ni los dispositivos push: el adaptador
/// vive en Bootstrapper (<c>WmsOperatorReachability</c>), sobre la presencia del hub y los dispositivos push de Notifications. Los dos métodos responden en lote, con los miembros que cumplen.
/// </summary>
public interface IWmsOperatorReachability
{
    /// <summary>Los que tienen QEP abierto ahora (conectados al hub, en cualquier pod si <c>Valkey:Areas:Presence</c> está prendida; si no,
    /// sólo en este). Lo usa el barrido de señal.</summary>
    Task<IReadOnlySet<Guid>> FindConnectedAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);

    /// <summary>Los conectados más los que tienen un dispositivo push registrado con <c>Notifications:Push:Provider = fcm</c>; el de una sesión revocada no cuenta (spec 989). Lo usará el
    /// motor de asignación (R4): sin hub ni push un operario no es alcanzable y no recibe ofertas.</summary>
    Task<IReadOnlySet<Guid>> FindReachableAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}
