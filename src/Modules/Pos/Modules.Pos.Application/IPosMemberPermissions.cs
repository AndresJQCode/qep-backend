namespace Modules.Pos.Application;

/// <summary>Tenancy y Authorization → Pos (adaptador en Bootstrapper): si un miembro tiene hoy un permiso. Lo usa el hub, que no
/// tiene claims de la petición para una suscripción que llega mucho después del apretón.</summary>
public interface IPosMemberPermissions
{
    /// <summary>Sólo una membresía activa del tenant concede algo.</summary>
    Task<bool> HasAsync(Guid tenantId, Guid memberId, string permission, CancellationToken cancellationToken);
}
