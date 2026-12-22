namespace Modules.Messaging.Application;

/// <summary>
/// Borrar y fusionar clientes (spec 2026-11-10, A-12; plan P4; tarjeta 602): antes de escribir <c>customer_id</c> en una conversación,
/// Mensajería toma el candado compartido del cliente y comprueba que siga existiendo, dentro de la transacción que escribe. El borrado
/// y la fusión toman el mismo candado exclusivo: si el borrado ganó la carrera, esto espera a su commit y devuelve <c>null</c>, y quien
/// llama no cuelga nada del cliente borrado; si ganó la fusión, devuelve el cliente que queda, y es ése, no el pedido, el que se
/// escribe. Un cliente desactivado a mano, sin fusionar, sigue valiendo. Exige una transacción abierta en el contexto de Mensajería: sin
/// ella el candado se soltaría al terminar su sentencia.
/// </summary>
public interface IMessagingCustomerReferenceLock
{
    /// <returns>El cliente que queda protegido hasta el commit: el pedido, o el que queda si lo fusionaron; <c>null</c> si ya no existe.
    /// Quien escribe usa este id, nunca el que pidió.</returns>
    Task<Guid?> HoldAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken);
}
