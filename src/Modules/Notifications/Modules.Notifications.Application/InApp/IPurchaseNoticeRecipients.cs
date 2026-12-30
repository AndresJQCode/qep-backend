namespace Modules.Notifications.Application;

/// <summary>
/// Tarjeta 943: si una persona puede recibir un aviso de la campana de Compras dirigido a ella (quien creó una orden que el
/// mayorista aprobó). El aviso nombra una orden y un proveedor, así que pide lo mismo que verlos. Notifications no ve Tenancy ni
/// Purchases, así que lo pregunta por este puerto, que adapta Bootstrapper.
/// </summary>
public interface IPurchaseNoticeRecipients
{
    /// <summary>True when the tenant has the Purchases module on, the membership is active in that tenant and one of its roles grants
    /// <c>purchases.order.read</c>. It throws when the read fails, so the message is retried and the notice is not lost.</summary>
    Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
}
