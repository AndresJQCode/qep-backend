using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>El líder y el estimador de una cotización de proyecto son miembros elegibles de Proyectos (spec 2026-12-19, la regla de
/// <c>GET /projects/members</c>); pueden ser la misma persona. Lo llaman crear y editar después del validador. Al editar sólo se valida el id que cambia respecto de lo
/// guardado (<paramref name="checkLead"/> y <paramref name="checkEstimator"/>): quien ya estaba y dejó de ser elegible (un rol que
/// perdió el permiso, un estimador que asignó Soporte) no deja la cotización imposible de guardar. El 422 lleva en
/// <c>errors</c> cada campo que falló, para que la pantalla marque el selector que es.</summary>
internal static class ProjectPlanMembers
{
    public static async Task EnsureEligibleAsync(
        IQuotationProjectMembers projectMembers,
        Guid tenantId,
        Guid leadMemberId,
        Guid estimatorMemberId,
        CancellationToken cancellationToken,
        bool checkLead = true,
        bool checkEstimator = true)
    {
        var toCheck = new List<Guid>(2);
        if (checkLead)
        {
            toCheck.Add(leadMemberId);
        }

        if (checkEstimator)
        {
            toCheck.Add(estimatorMemberId);
        }

        if (toCheck.Count == 0)
        {
            return;
        }

        var eligible = await projectMembers.FindEligibleAsync(tenantId, [.. toCheck.Distinct()], cancellationToken);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (checkLead && !eligible.Contains(leadMemberId))
        {
            errors["LeadMemberId"] = ["Quien lidera la cotización tiene que poder trabajar en proyectos."];
        }

        if (checkEstimator && !eligible.Contains(estimatorMemberId))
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
