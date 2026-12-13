using Modules.Customers.Application;
using Modules.Identity.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// <c>author.displayName</c> de las notas de un cliente (spec 2026-10-11 §4.2): la regla interna de
/// <see cref="MemberDisplayName"/> (nombre o correo), de las mismas fuentes que <see cref="MessagingMemberNames"/>. A diferencia
/// de aquella, la nota guarda el <b>usuario</b> y no la membresía, así que se busca la membresía del usuario en el
/// tenant. Quien ya no tiene membresía ni usuario no aparece en el diccionario, y Customers lo muestra como «Usuario
/// eliminado»: la pantalla nunca recibe <c>null</c>.
/// </summary>
internal sealed class CustomersAuthorNames(IMembershipRepository memberships, IUserDirectory users) : ICustomerAuthorNames
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        // Pocos autores distintos por ficha: una lectura de membresía por autor es más simple que un método de lote en Tenancy.
        var found = new List<(Guid UserId, Membership? Membership)>();
        foreach (var userId in userIds.Distinct())
        {
            found.Add((userId, await memberships.FindByUserAndTenantAsync(userId, new TenantId(tenantId), cancellationToken)));
        }

        // Los correos de quienes no tienen nombre, en cambio, van en un solo viaje a Identity.
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, found.Select(item => (item.UserId, item.Membership?.DisplayName)), cancellationToken);
        foreach (var (userId, membership) in found)
        {
            if (MemberDisplayName.ForConsole(membership?.DisplayName, emails.GetValueOrDefault(userId)) is { } name)
            {
                names[userId] = name;
            }
        }

        return names;
    }
}
