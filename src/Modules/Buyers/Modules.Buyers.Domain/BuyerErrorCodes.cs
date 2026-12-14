namespace Modules.Buyers.Domain;

/// <summary>Códigos de error de la cuenta de comprador del contrato HTTP.</summary>
public static class BuyerErrorCodes
{
    public const string CredentialsInvalid = "store.buyer.credentials_invalid";
    public const string EmailNotVerified = "store.buyer.email_not_verified";
    public const string SessionInvalid = "store.buyer.session_invalid";
    public const string TokenInvalid = "store.buyer.token_invalid";
    public const string PasswordIncorrect = "store.buyer.password_incorrect";
    public const string ConsentRequired = "store.buyer.consent_required";

    /// <summary>
    /// 429 del login: demasiados intentos de contraseña en la ventana, del mismo correo e IP o del correo desde cualquier IP
    /// (<c>BuyerLoginLockout</c>). Sale igual exista o no la cuenta, así que no revela qué correos están registrados.
    /// </summary>
    public const string LoginLocked = "store.buyer.login_locked";

    public const string CaptchaInvalid = "store.buyer.captcha_invalid";
    public const string DocumentTypeNotAllowed = "store.buyer.document_type_not_allowed";
    public const string IdentificationNumberNotNumeric = "store.buyer.identification_number_not_numeric";

    /// <summary>Interno: nunca llega al cliente, para no revelar qué correos existen.</summary>
    public const string EmailTaken = "store.buyer.email_taken";

    public const string StoreNotFound = "store.public.not_found";
    public const string VisitorIpRequired = "store.public.visitor_ip_required";
}
