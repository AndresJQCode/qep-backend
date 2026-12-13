using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Scheduling.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Las membresías que la Agenda puede nombrar: el miembro vinculado a un recurso y, por el usuario de la sesión, el alcance de quien no
/// tiene «ver todas las agendas». Calco de <see cref="HrMemberDirectory"/>. Sin caché; toda lectura va acotada al tenant, así que una
/// membresía de otro tenant no aparece. Los nombres son de la consola: regla interna de <see cref="MemberDisplayName"/> (nombre o
/// correo).
/// </summary>
internal sealed class SchedulingMemberDirectory(TenancyDbContext tenancy, IUserDirectory users) : ISchedulingMemberDirectory
{
    public async Task<IReadOnlyList<SchedulingMemberRef>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return [];
        }

        var ids = memberIds.Distinct().Select(id => new MembershipId(id)).ToArray();
        var tenant = new TenantId(tenantId);
        var memberships = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && ids.Contains(membership.Id))
            .ToListAsync(cancellationToken);
        return await ToRefsAsync(memberships, cancellationToken);
    }

    public async Task<SchedulingMemberRef?> FindBySubjectAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var membership = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.UserId == subjectId)
            .OrderBy(candidate => candidate.State)
            .FirstOrDefaultAsync(cancellationToken);
        return membership is null ? null : (await ToRefsAsync([membership], cancellationToken))[0];
    }

    private async Task<List<SchedulingMemberRef>> ToRefsAsync(
        IReadOnlyList<Membership> memberships, CancellationToken cancellationToken)
    {
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, memberships.Select(membership => (membership.UserId, membership.DisplayName)), cancellationToken);
        return memberships.Select(membership => new SchedulingMemberRef(
            membership.Id.Value,
            MemberDisplayName.ForConsole(
                membership.DisplayName, emails.GetValueOrDefault(membership.UserId), MemberDisplayName.NoName),
            membership.State == MembershipState.Active)).ToList();
    }
}

/// <summary>El nombre visible del tenant: la sede principal que aprovisiona el primer acceso se llama como él (plan, corrección 12).</summary>
internal sealed class SchedulingTenantDirectory(ITenantDirectory tenants) : ISchedulingTenantDirectory
{
    public Task<string?> GetDisplayNameAsync(Guid tenantId, CancellationToken cancellationToken) =>
        tenants.GetDisplayNameAsync(new TenantId(tenantId), cancellationToken);
}
