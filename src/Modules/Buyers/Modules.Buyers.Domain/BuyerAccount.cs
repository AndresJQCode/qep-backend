namespace Modules.Buyers.Domain;

/// <summary>
/// La aceptación de la política de datos que el comprador hizo al registrarse: su IP y la tienda donde la aceptó. La cuenta la guarda
/// pendiente y <see cref="BuyerAccount.ReleasePendingConsent"/> la convierte en fila de <c>buyers.consents</c> cuando el correo se
/// verifica; antes de eso nadie probó que el correo es de quien aceptó.
/// </summary>
public sealed record PendingBuyerConsent(string VisitorIp, string StoreHost);

public sealed class BuyerAccount
{
    /// <summary>Una cuenta sin verificar se puede purgar pasado este tiempo.</summary>
    public static readonly TimeSpan UnverifiedRetention = TimeSpan.FromDays(7);

    private BuyerAccount()
    {
    }

    public Guid Id { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public DateTimeOffset? EmailVerifiedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>IP del visitante que registró la cuenta; <c>null</c> sin consentimiento pendiente (cuentas de antes de este campo).</summary>
    public string? PendingConsentVisitorIp { get; private set; }

    public string? PendingConsentStoreHost { get; private set; }

    /// <summary>El momento del registro que aceptó, no el de la verificación.</summary>
    public DateTimeOffset? PendingConsentAcceptedAt { get; private set; }

    public bool IsVerified => EmailVerifiedAt is not null;

    public static BuyerAccount Register(
        Guid id, string normalizedEmail, string passwordHash, DateTimeOffset now, PendingBuyerConsent? consent = null)
    {
        var account = new BuyerAccount
        {
            Id = id,
            Email = normalizedEmail,
            PasswordHash = passwordHash,
            CreatedAt = now,
            UpdatedAt = now,
        };
        account.KeepConsentPending(consent, now);
        return account;
    }

    /// <summary>El último registro manda: pisa la contraseña y el consentimiento pendiente, que es el del único token vivo.</summary>
    public void ReplacePendingRegistration(string passwordHash, DateTimeOffset now, PendingBuyerConsent? consent = null)
    {
        if (IsVerified)
            throw new InvalidOperationException("A verified account cannot be replaced by a new registration.");

        PasswordHash = passwordHash;
        UpdatedAt = now;
        KeepConsentPending(consent, now);
    }

    /// <summary>
    /// Devuelve la fila de consentimiento del registro pendiente (correo de la cuenta, IP, tienda y momento del registro) y limpia lo
    /// pendiente, así que sale una sola vez por cuenta. <c>null</c> si no hay nada pendiente. Quien la pide la agrega en el mismo
    /// guardado que la verificación del correo.
    /// </summary>
    public BuyerConsent? ReleasePendingConsent(Guid consentId)
    {
        if (PendingConsentVisitorIp is null || PendingConsentStoreHost is null || PendingConsentAcceptedAt is null)
            return null;

        var consent = BuyerConsent.Record(
            consentId, Id, Email, PendingConsentVisitorIp, PendingConsentStoreHost, PendingConsentAcceptedAt.Value);
        PendingConsentVisitorIp = null;
        PendingConsentStoreHost = null;
        PendingConsentAcceptedAt = null;
        return consent;
    }

    /// <summary>
    /// Descarta el consentimiento pendiente sin escribir nada en <c>buyers.consents</c>: quien restablece la contraseña prueba el
    /// correo pero no que sea quien aceptó la política al registrarse, así que esa aceptación no sirve de prueba legal.
    /// </summary>
    public void DiscardPendingConsent()
    {
        PendingConsentVisitorIp = null;
        PendingConsentStoreHost = null;
        PendingConsentAcceptedAt = null;
    }

    private void KeepConsentPending(PendingBuyerConsent? consent, DateTimeOffset now)
    {
        PendingConsentVisitorIp = consent?.VisitorIp;
        PendingConsentStoreHost = consent?.StoreHost;
        PendingConsentAcceptedAt = consent is null ? null : now;
    }

    /// <summary>
    /// Un reenvío de la verificación cuenta como el último registro: reinicia <see cref="UnverifiedRetention"/>, para que la purga
    /// no mate el enlace recién enviado. Una cuenta verificada no cambia.
    /// </summary>
    public void MarkVerificationResent(DateTimeOffset now)
    {
        if (IsVerified) return;

        UpdatedAt = now;
    }

    public void MarkEmailVerified(DateTimeOffset now)
    {
        if (IsVerified) return;

        EmailVerifiedAt = now;
        UpdatedAt = now;
    }

    public void ChangePasswordHash(string passwordHash, DateTimeOffset now)
    {
        PasswordHash = passwordHash;
        UpdatedAt = now;
    }
}
