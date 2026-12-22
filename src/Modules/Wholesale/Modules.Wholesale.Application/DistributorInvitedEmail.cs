using Modules.Wholesale.Domain;

namespace Modules.Wholesale.Application;

/// <summary>
/// La regla de la invitación (spec 598): sólo la cuenta del correo invitado la acepta. Vive una sola vez, aquí, porque la
/// necesitan el servicio de aceptación y la composición (<c>session</c> y <c>session-with-password</c>), y la comparación es la
/// de <see cref="Distributor.InvitedEmailMatches"/>: sin mayúsculas ni espacios, carácter a carácter como Identity.
/// </summary>
public static class DistributorInvitedEmail
{
    /// <summary>403 <c>wholesale.invitation.email_mismatch</c> si <paramref name="accountEmail"/> no es el invitado; una cuenta
    /// sin correo tampoco lo es.</summary>
    public static void Ensure(Distributor invitation, string? accountEmail)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        if (!invitation.InvitedEmailMatches(accountEmail))
        {
            throw WholesaleConflicts.InvitationEmailMismatch();
        }
    }
}
