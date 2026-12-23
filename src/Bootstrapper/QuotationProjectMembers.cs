using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>Projects → Quotations (spec 2026-12-19): líder y estimador de una cotización de proyecto tienen que ser miembros elegibles
/// de Proyectos. Delega en <see cref="IProjectsMemberDirectory.IsEligibleAsync"/>, la misma regla de <c>GET /projects/members</c>, para
/// que lo que la pantalla ofrece y lo que la cotización acepta no diverjan (Quotations no referencia Projects). Son dos ids como mucho.</summary>
internal sealed class QuotationProjectMembers(IProjectsMemberDirectory directory) : IQuotationProjectMembers
{
    public async Task<IReadOnlySet<Guid>> FindEligibleAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        var eligible = new HashSet<Guid>();
        foreach (var memberId in memberIds.Distinct())
        {
            if (await directory.IsEligibleAsync(tenantId, memberId, cancellationToken))
            {
                eligible.Add(memberId);
            }
        }

        return eligible;
    }
}
