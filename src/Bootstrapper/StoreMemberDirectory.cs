using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Store.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>Tenancy → Store: el nombre, la vigencia y el owner de los miembros que la tienda nombra como asesor. El nombre sólo se
/// lee en los ajustes de la consola (la tienda pública no nombra miembros): regla interna de <see cref="MemberDisplayName"/>
/// (nombre o correo).</summary>
internal sealed class StoreMemberDirectory(TenancyDbContext tenancy, IUserDirectory users) : IStoreMemberDirectory
{
    public async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var tenant = new TenantId(tenantId);
        var ids = memberIds.Distinct().Select(id => new MembershipId(id)).ToArray();
        var found = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && ids.Contains(membership.Id))
            .ToListAsync(cancellationToken);
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, found.Select(membership => (membership.UserId, membership.DisplayName)), cancellationToken);
        return found.ToDictionary(
            membership => membership.Id.Value,
            membership => MemberDisplayName.ForConsole(
                membership.DisplayName, emails.GetValueOrDefault(membership.UserId), MemberDisplayName.NoName));
    }

    public async Task<bool> IsActiveMemberAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(membershipId);
        return await tenancy.Memberships.AsNoTracking()
            .AnyAsync(
                membership => membership.Id == id
                    && membership.TenantId == tenant
                    && membership.State == MembershipState.Active,
                cancellationToken);
    }

    public async Task<Guid> FindOwnerMembershipIdAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var owner = await tenancy.Tenants.AsNoTracking()
            .Where(row => row.Id == tenant)
            .Select(row => (MembershipId?)row.OwnerMembershipId)
            .SingleOrDefaultAsync(cancellationToken);
        return owner?.Value
            ?? throw new InvalidOperationException($"The tenant {tenantId} does not exist, so it has no owner membership.");
    }
}
