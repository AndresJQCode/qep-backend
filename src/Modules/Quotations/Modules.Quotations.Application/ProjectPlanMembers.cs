using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>El líder y el estimador de una cotización de proyecto son membresías <c>Active</c> del tenant (D-10); pueden ser la
/// misma persona y no se revisa qué permisos tiene cada una. Lo llaman crear y editar después del validador. El 422 lleva en
/// <c>errors</c> cada campo que falló, para que la pantalla marque el selector que es.</summary>
internal static class ProjectPlanMembers
{
    public static async Task EnsureActiveAsync(
        IQuotationActiveMembers activeMembers,
        Guid tenantId,
        Guid leadMemberId,
        Guid estimatorMemberId,
        CancellationToken cancellationToken)
    {
        var active = await activeMembers.FindActiveAsync(
            tenantId, [.. new[] { leadMemberId, estimatorMemberId }.Distinct()], cancellationToken);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!active.Contains(leadMemberId))
        {
            errors["LeadMemberId"] = ["Quien lidera la cotización tiene que ser un miembro activo de tu empresa."];
        }

        if (!active.Contains(estimatorMemberId))
        {
            errors["EstimatorMemberId"] = ["Quien estima el alcance tiene que ser un miembro activo de tu empresa."];
        }

        if (errors.Count > 0)
        {
            throw new QuotationsDomainException(
                ProjectErrors.MemberInvalid,
                "El líder y el estimador tienen que ser miembros activos de la empresa.",
                errors);
        }
    }
}
