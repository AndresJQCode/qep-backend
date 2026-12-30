namespace Modules.Pos.Application;

/// <summary>El nombre del cajero, tal como se congela en la caja y sale en el ticket: el de la membresía o, sin él, una etiqueta.
/// Llega al cliente, así que nunca es el correo (decisión del owner, 2026-12-13).</summary>
public interface IPosCashierLookup
{
    Task<string?> FindNameAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken);

    /// <summary>El mismo nombre para la cuenta de mesa: sin nombre en la membresía la etiqueta es la del mesero.</summary>
    Task<string?> FindWaiterNameAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken);
}
