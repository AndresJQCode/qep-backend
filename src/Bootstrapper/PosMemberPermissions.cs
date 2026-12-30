using Microsoft.EntityFrameworkCore;
using Modules.Pos.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>Spec 909: el permiso actual de un miembro para el hub, de la membresía activa y sus roles, sin caché: un rol quitado
/// después del apretón detiene la siguiente suscripción. Como <c>SupportMemberPermissions</c>.</summary>
internal sealed class PosMemberPermissions(TenancyDbContext tenancy, IRolePermissionChecker permissions) : IPosMemberPermissions
{
    public async Task<bool> HasAsync(Guid tenantId, Guid memberId, string permission, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(memberId);
        var membership = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.Id == id && candidate.State == MembershipState.Active)
            .SingleOrDefaultAsync(cancellationToken);
        return membership is not null
            && await permissions.AnyGrantsAsync(tenant, membership.Roles, permission, cancellationToken);
    }
}
