using Modules.Identity.Application;
using Modules.Shopify.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>Spec 2026-10-15 §6.1 y §6.2: el asesor de la tienda, por Tenancy e Identity. Copia la regla de
/// <see cref="PipelineActiveMembers"/> (estado filtrado acá) y, para el nombre, la regla interna de
/// <see cref="MemberDisplayName"/> (nombre o correo): el asesor se ve en la consola.</summary>
internal sealed class ShopifyMemberDirectory(IMembershipRepository memberships, IUserDirectory users) : IShopifyMemberDirectory
{
    public async Task<bool> IsActiveMemberAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken) =>
        await FindAsync(tenantId, membershipId, cancellationToken) is { State: MembershipState.Active };

    public async Task<string?> NameAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken)
    {
        var membership = await FindAsync(tenantId, membershipId, cancellationToken);
        if (membership is null)
        {
            return null;
        }

        var email = string.IsNullOrWhiteSpace(membership.DisplayName)
            ? await users.GetEmailAsync(membership.UserId, cancellationToken)
            : null;
        return MemberDisplayName.ForConsole(membership.DisplayName, email);
    }

    // Spec 2026-11-17 (onboarding) §4.1: las opciones del paso «Asesor». Una membresía sin nombre ni correo no se ofrece: la
    // pantalla no tendría qué mostrar.
    public async Task<IReadOnlyList<ShopifyMemberOption>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var active = (await memberships.ListByTenantAsync(new TenantId(tenantId), cancellationToken))
            .Where(membership => membership.State == MembershipState.Active)
            .ToList();
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, active.Select(membership => (membership.UserId, membership.DisplayName)), cancellationToken);
        var options = new List<ShopifyMemberOption>();
        foreach (var membership in active)
        {
            if (MemberDisplayName.ForConsole(membership.DisplayName, emails.GetValueOrDefault(membership.UserId)) is { } name)
            {
                options.Add(new ShopifyMemberOption(membership.Id.Value, name));
            }
        }

        return options
            .OrderBy(option => option.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(option => option.MembershipId)
            .ToArray();
    }

    // ListByIdsAsync ya filtra por tenant: una membresía de otro tenant no aparece.
    private async Task<Membership?> FindAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken)
    {
        var found = await memberships.ListByIdsAsync(new TenantId(tenantId), [new MembershipId(membershipId)], cancellationToken);
        return found.Count > 0 ? found[0] : null;
    }
}
