namespace Modules.Notifications.Application;

/// <summary>
/// Spec 2026-12-22 §2 (tarjeta 641): quién recibe el aviso de un hito listo para cobrar (por fecha o, desde la tarjeta 802, el de una
/// fase entregada). Notifications no ve Tenancy ni Projects, así que lo pregunta por este puerto, que adapta Bootstrapper.
/// </summary>
public interface IProjectBillingNoticeRecipients
{
    /// <summary>The active memberships of the tenant that administer the billing of projects (<c>projects.billing.manage</c>), every one of
    /// them: there is no cap. Only by the tenant it is given: a member of another tenant is never listed. It throws when the read fails, so
    /// the message is retried and the notice is not lost; nobody with the permission, or the Projects module off, is an empty list, not an
    /// error.</summary>
    Task<IReadOnlyList<Guid>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}
