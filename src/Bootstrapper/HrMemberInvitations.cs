using BuildingBlocks.Application;
using Modules.Authorization.Application;
using Modules.Hr.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Invita desde Hr corriendo el caso de uso de Tenancy entero (calco de <see cref="ShopifySetupCompanies"/>): el rol asignable, el
/// techo de privilegios, la auditoría y el correo del outbox son los de la invitación desde Miembros.
/// </summary>
internal sealed class HrMemberInvitations(ICommandHandler<InviteMemberCommand, MembershipDto> invite) : IHrMemberInvitations
{
    public async Task<Guid> InviteEmployeeAsync(
        Guid tenantId, string email, string displayName, string correlationId, CancellationToken cancellationToken)
    {
        var membership = await invite.HandleAsync(
            new InviteMemberCommand(
                new TenantId(tenantId), email, Name(displayName), null, [RoleTemplateKeys.Employee], correlationId),
            cancellationToken);
        return membership.Id.Value;
    }

    // Los nombres de Hr suman hasta 201; el validador de Tenancy rechaza más de 150 con un campo que la ficha no tiene.
    private static string Name(string displayName)
    {
        var trimmed = displayName.Trim();
        return trimmed.Length <= Membership.DisplayNameMaxLength
            ? trimmed
            : trimmed[..Membership.DisplayNameMaxLength].TrimEnd();
    }
}
