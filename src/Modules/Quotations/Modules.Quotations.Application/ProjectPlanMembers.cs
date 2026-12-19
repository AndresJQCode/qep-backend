using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>El líder y el estimador de una cotización de proyecto son miembros elegibles de Proyectos (spec 2026-12-19, la regla de
/// <c>GET /projects/members</c>); pueden ser la misma persona. Lo llaman crear y editar después del validador. El 422 lleva en
/// <c>errors</c> cada campo que falló, para que la pantalla marque el selector que es.</summary>
internal static class ProjectPlanMembers
{
    public static async Task EnsureEligibleAsync(
        IQuotationProjectMembers projectMembers,
        Guid tenantId,
        Guid leadMemberId,
        Guid estimatorMemberId,
        CancellationToken cancellationToken)
    {
        var eligible = await projectMembers.FindEligibleAsync(
            tenantId, [.. new[] { leadMemberId, estimatorMemberId }.Distinct()], cancellationToken);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!eligible.Contains(leadMemberId))
        {
            errors["LeadMemberId"] = ["Quien lidera la cotización tiene que poder trabajar en proyectos."];
        }

        if (!eligible.Contains(estimatorMemberId))
        {
            errors["EstimatorMemberId"] = ["Quien estima el alcance tiene que poder trabajar en proyectos."];
        }

        if (errors.Count > 0)
        {
            throw new QuotationsDomainException(
                ProjectErrors.MemberInvalid,
                "El líder y el estimador tienen que ser miembros que puedan trabajar en proyectos.",
                errors);
        }
    }
}
