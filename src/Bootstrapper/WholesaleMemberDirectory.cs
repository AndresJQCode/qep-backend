using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Modules.Wholesale.Application;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Wholesale: el padrón del mayorista (forma de <see cref="PurchasesMemberDirectory"/>). Asesor puede ser cualquier
/// membresía activa, sin filtro de rol (D-15). Los nombres se leen en cualquier estado, para que un asesor ido siga nombrado. Son de
/// la consola: regla interna de <see cref="MemberDisplayName"/> (nombre o correo); una membresía sin ninguno no viene en
/// <see cref="FindNamesAsync"/> y el composer pone «Sin nombre».
/// </summary>
internal sealed class WholesaleMemberDirectory(TenancyDbContext tenancy, IUserDirectory users) : IWholesaleMemberDirectory
{
    public async Task<IReadOnlyList<WholesaleMember>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var rows = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.State == MembershipState.Active)
            .Select(membership => new { membership.Id, membership.UserId, membership.DisplayName })
            .ToListAsync(cancellationToken);
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, rows.Select(row => (row.UserId, row.DisplayName)), cancellationToken);

        return rows
            .Select(row => new WholesaleMember(
                row.Id.Value,
                MemberDisplayName.ForConsole(row.DisplayName, emails.GetValueOrDefault(row.UserId), MemberDisplayName.NoName)))
            .OrderBy(member => member.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(member => member.MemberId)
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var ids = memberIds.Distinct().Select(id => new MembershipId(id)).ToArray();
        var tenant = new TenantId(tenantId);
        var rows = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && ids.Contains(membership.Id))
            .Select(membership => new { membership.Id, membership.UserId, membership.DisplayName })
            .ToListAsync(cancellationToken);
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, rows.Select(row => (row.UserId, row.DisplayName)), cancellationToken);

        return rows
            .Select(row => (row.Id, Name: MemberDisplayName.ForConsole(row.DisplayName, emails.GetValueOrDefault(row.UserId))))
            .Where(row => row.Name is not null)
            .ToDictionary(row => row.Id.Value, row => row.Name!);
    }

    public Task<Guid?> FindUserIdByEmailAsync(string email, CancellationToken cancellationToken) =>
        users.FindUserIdByEmailAsync(email, cancellationToken);
}

/// <summary>Tenancy → Wholesale: el nombre vigente de los tenants distribuidores, en una consulta por página.</summary>
internal sealed class WholesaleTenantDirectory(TenancyDbContext tenancy) : IWholesaleTenantDirectory
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken)
    {
        if (tenantIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var ids = tenantIds.Distinct().Select(id => new TenantId(id)).ToArray();
        var rows = await tenancy.Tenants.AsNoTracking()
            .Where(tenant => ids.Contains(tenant.Id))
            .Select(tenant => new { tenant.Id, tenant.DisplayName })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id.Value, row => row.DisplayName);
    }
}
