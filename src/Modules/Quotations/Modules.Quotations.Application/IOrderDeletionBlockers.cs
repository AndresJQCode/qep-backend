namespace Modules.Quotations.Application;

/// <summary>
/// Tarjeta 606: ¿otro módulo ya tiene algo de este pedido (una guía viva de Coordinadora o el pedido en manos de la bodega)?
/// Quotations declara el puerto y Bootstrapper lo implementa sobre las tablas de esos módulos, así Quotations no los referencia.
/// Una reserva simple del WMS no cuenta: la libera el evento del borrado.
/// </summary>
public interface IOrderDeletionBlockers
{
    Task<bool> AnyAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);
}
