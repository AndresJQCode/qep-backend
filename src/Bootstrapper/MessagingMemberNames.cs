using Modules.Identity.Application;
using Modules.Messaging.Application;
using Modules.Pipeline.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// <c>sentBy.displayName</c> (spec 2026-10-09 §8.7): copia de <see cref="IntegrationsConnectionAuthorNames"/>,
/// la regla interna de <see cref="MemberDisplayName"/> (nombre o correo; la de <c>FindDisplayNameAsync</c> es la de cara al
/// cliente). Sólo membresías del tenant; la que ya no está no aparece en el
/// diccionario, y Messaging la muestra como «Miembro eliminado» (D-M20): la pantalla nunca recibe <c>null</c>.
/// Pipeline usa el mismo FindAsync por <c>IPipelineMemberNames</c> (spec 2026-10-13 §6: el dueño del negocio y el actor del
/// historial), así la regla vive en un solo lugar. The app hub names who is composing with it too (plan N12).
/// </summary>
internal sealed class MessagingMemberNames(IMembershipRepository memberships, IUserDirectory users)
    : IMessagingMemberNames, IPipelineMemberNames, Bootstrapper.Realtime.IRealtimeMemberNames
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        if (memberIds.Count == 0)
        {
            return names;
        }

        var scoped = await memberships.ListByIdsAsync(
            new TenantId(tenantId), memberIds.Select(id => new MembershipId(id)).ToArray(), cancellationToken);
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, scoped.Select(membership => (membership.UserId, membership.DisplayName)), cancellationToken);
        foreach (var membership in scoped)
        {
            if (MemberDisplayName.ForConsole(membership.DisplayName, emails.GetValueOrDefault(membership.UserId)) is { } name)
            {
                names[membership.Id.Value] = name;
            }
        }

        return names;
    }

    public async Task<string?> FindDisplayNameAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var scoped = await memberships.ListByIdsAsync(new TenantId(tenantId), [new MembershipId(memberId)], cancellationToken);
        // Regla hacia el cliente: este nombre llega por WhatsApp ({asesor}), así que nunca es el correo.
        return MemberDisplayName.ForCustomer(scoped.Count > 0 ? scoped[0].DisplayName : null);
    }
}
