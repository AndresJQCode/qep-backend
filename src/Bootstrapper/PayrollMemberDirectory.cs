using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Payroll.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// El nombre de quien actúa en el historial del período: la membresía del tenant de un usuario (<c>Membership.UserId</c>). Calco de
/// <see cref="HrMemberDirectory.FindBySubjectAsync"/>. Sin caché; toda lectura va acotada al tenant. La foto es de la consola: regla
/// interna de <see cref="MemberDisplayName"/> (nombre o correo); sin ninguno, null y <c>PeriodActors</c> pone «Sin nombre».
/// </summary>
internal sealed class PayrollMemberDirectory(TenancyDbContext tenancy, IUserDirectory users, IRolePermissionChecker permissions)
    : IPayrollMemberDirectory
{
    private Task<Membership?> FindMembershipAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        return tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.UserId == subjectId)
            .OrderBy(candidate => candidate.State)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Guid?> FindMembershipIdAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken) =>
        (await FindMembershipAsync(tenantId, subjectId, cancellationToken))?.Id.Value;

    // Calco de HrMemberDirectory.ListWithPermissionAsync: sólo se pregunta por las membresías activas, porque una suspendida o quitada
    // no gestiona nada aunque su rol conceda el permiso.
    public async Task<IReadOnlyList<Guid>> ListUserIdsWithPermissionAsync(
        Guid tenantId, string permission, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        var userIds = new List<Guid>();
        foreach (var membership in active)
        {
            if (await permissions.AnyGrantsAsync(tenant, membership.Roles, permission, cancellationToken))
            {
                userIds.Add(membership.UserId);
            }
        }

        return userIds;
    }

    public async Task<Guid?> FindActiveUserIdAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(memberId);
        return await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.Id == id && candidate.State == MembershipState.Active)
            .Select(candidate => (Guid?)candidate.UserId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<string?> FindDisplayNameAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken)
    {
        var membership = await FindMembershipAsync(tenantId, subjectId, cancellationToken);
        if (membership is null)
        {
            return null;
        }

        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, [(membership.UserId, membership.DisplayName)], cancellationToken);
        return MemberDisplayName.ForConsole(membership.DisplayName, emails.GetValueOrDefault(membership.UserId));
    }
}
