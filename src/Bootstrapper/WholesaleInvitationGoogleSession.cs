using Modules.Identity.Application;
using Modules.Tenancy.Application;
using Modules.Wholesale.Application;
using Modules.Wholesale.Domain;

namespace Bootstrapper;

/// <summary>
/// El paso de Identity de <c>POST /api/v1/wholesale-invitations/{token}/session</c> con Google (D-4), sacado del endpoint para
/// probarlo sin contenedores. Spec 598: la cuenta tiene que ser la del correo invitado, y se comprueba dentro del lock y antes de
/// vincular o aprovisionar nada. La sesión se abre para exactamente el usuario que se encontró o se aprovisionó:
/// <list type="number">
/// <item>Primero el correo de la cuenta: el del usuario que ya tiene el subject (un subject vinculado abre su cuenta, que puede
/// tener otro correo que el del token) o, si no tiene usuario, el correo verificado. Si no es el invitado, 403
/// <c>email_mismatch</c>.</item>
/// <item>Primero se vincula (<see cref="IProviderLinking"/>): si el subject ya tiene usuario, o el correo verificado ya tiene uno,
/// ése es el usuario y no se aprovisiona nada.</item>
/// <item>Sólo si ninguno de los dos tiene usuario (<c>invitation_required</c>) se aprovisiona por el correo verificado y se vuelve
/// a vincular, que ahora encuentra a ese usuario por el correo.</item>
/// </list>
/// <para>Identity guarda con su propio DbContext, fuera de la transacción del lock de Tenancy, así que lo aprovisionado no se
/// puede deshacer con un rollback: la atomicidad sale del orden, que aprovisiona sólo cuando ya se sabe que ese usuario es el que
/// se va a usar. El lock es por el correo verificado, el mismo que se aprovisiona.</para>
/// </summary>
public sealed class WholesaleInvitationGoogleSession(
    ITenancyUnitOfWork tenancyUnitOfWork,
    IIdentityProvisioning identityProvisioning,
    IProviderLinking providerLinking,
    IProviderIdentityResolver identityResolver,
    IUserDirectory userDirectory)
{
    // El único proveedor externo (ADR 0014), igual que en AuthSessionEndpoints.
    public const string Provider = "google";

    private const string NoUserForIdentity = "invitation_required";

    /// <param name="invitation">La invitación pendiente: el correo de la cuenta tiene que ser el suyo.</param>
    /// <param name="verifiedEmail">El correo del token de Google, que quien llama ya comprobó verificado.</param>
    /// <returns>El usuario de la sesión, o la denegación de Identity (un 403 genérico).</returns>
    public async Task<ProviderLinkOutcome> OpenAsync(
        Distributor invitation,
        string verifiedEmail,
        string subject,
        CancellationToken cancellationToken)
    {
        await using var lifecycle = await tenancyUnitOfWork.BeginUserLifecycleScopeAsync(verifiedEmail, cancellationToken);

        // Spec 598: antes de vincular o aprovisionar. Manda el correo de la cuenta del subject, no el del token.
        var accountEmail = await identityResolver.ResolveUserIdAsync(Provider, subject, cancellationToken) is { } linkedUserId
            ? await userDirectory.GetEmailAsync(linkedUserId, cancellationToken)
            : verifiedEmail;
        DistributorInvitedEmail.Ensure(invitation, accountEmail);

        var outcome = await providerLinking.LinkAndActivateAsync(Provider, subject, verifiedEmail, true, cancellationToken);
        if (outcome.DenialReason == NoUserForIdentity)
        {
            var provisioned = await identityProvisioning.GetOrProvisionInvitedUserAsync(verifiedEmail, cancellationToken);
            outcome = await providerLinking.LinkAndActivateAsync(Provider, subject, verifiedEmail, true, cancellationToken);
            if (outcome.UserId != provisioned)
            {
                throw new InvalidOperationException("The provisioned user was not the one linked to the Google identity.");
            }
        }

        if (outcome.IsDenied)
        {
            return outcome;
        }

        await lifecycle.CommitAsync(cancellationToken);
        return outcome;
    }
}
