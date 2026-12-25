namespace Modules.Notifications.Application;

/// <summary>
/// Tarjeta 812: si el responsable de un proyecto puede recibir el aviso de sus horas. El aviso lleva el nombre del proyecto y los minutos, así
/// que pide lo mismo que verlos. Notifications no ve Tenancy ni Projects, así que lo pregunta por este puerto, que adapta Bootstrapper.
/// Spec 796: lo usan también los avisos de seguimiento de una cotización de proyecto, que llevan su nombre y piden el mismo
/// <c>projects.read</c> al líder.
/// </summary>
public interface IProjectHoursNoticeRecipients
{
    /// <summary>True when the membership is active in that tenant and one of its roles grants <c>projects.read</c>. It throws when the read
    /// fails, so the message is retried and the notice is not lost.</summary>
    Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
}
