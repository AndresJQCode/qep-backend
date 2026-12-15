using Modules.Pipeline.Application;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>Spec 2026-10-13 §4.2: el dueño de un negocio tiene que ser una membresía <c>Active</c> del tenant. Lee Tenancy por
/// <see cref="IMembershipRepository"/> (como <see cref="MessagingMemberNames"/>), que ya filtra por tenant; el estado se filtra acá
/// porque <c>ListByIdsAsync</c> devuelve cualquier estado. Spec 2026-12-15 §2: la misma regla («membresía <c>Active</c> del tenant») decide
/// quién puede ser líder o estimador de una cotización de proyecto, así que el mismo adaptador sirve al segundo puerto
/// (<see cref="IQuotationActiveMembers"/>), como <see cref="MessagingMemberNames"/> sirve a <see cref="IPipelineMemberNames"/>.</summary>
internal sealed class PipelineActiveMembers(IMembershipRepository memberships) : IPipelineActiveMembers, IQuotationActiveMembers
{
    public async Task<IReadOnlySet<Guid>> FindActiveAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var scoped = await memberships.ListByIdsAsync(
            new TenantId(tenantId), memberIds.Select(id => new MembershipId(id)).ToArray(), cancellationToken);
        return scoped
            .Where(membership => membership.State == MembershipState.Active)
            .Select(membership => membership.Id.Value)
            .ToHashSet();
    }

    /// <summary>D21 del spec del frontend: <c>ListByTenantAsync</c> trae el tenant en cualquier estado, y el estado se filtra acá,
    /// igual que en <see cref="FindActiveAsync"/>.</summary>
    public async Task<IReadOnlyList<Guid>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var all = await memberships.ListByTenantAsync(new TenantId(tenantId), cancellationToken);
        return [.. all.Where(membership => membership.State == MembershipState.Active).Select(membership => membership.Id.Value)];
    }
}
