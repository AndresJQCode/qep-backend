namespace Modules.Notifications.Application;

/// <summary>
/// Tarjetas 812 y 815: si una persona puede recibir un aviso de la campana de Proyectos dirigido a ella: el responsable, el de las horas de su
/// proyecto; el líder de una cotización de proyecto, «Pasar a precio», la respuesta del cliente y los dos de seguimiento. El aviso lleva nombres y cifras de lo que
/// anuncia, así que pide lo mismo que verlo. Notifications no ve Tenancy ni Projects, así que lo pregunta por este puerto, que adapta
/// Bootstrapper.
/// </summary>
public interface IProjectNoticeRecipients
{
    /// <summary>True when the tenant has the Projects module on, the membership is active in that tenant and one of its roles grants
    /// <c>projects.read</c>. It throws when the read fails, so the message is retried and the notice is not lost.</summary>
    Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
}
