namespace Modules.Store.Domain;

/// <summary>Los campos del checkout que el tenant puede hacer opcionales.</summary>
public sealed record StoreCheckoutFields(bool EmailRequired)
{
    /// <summary>El valor inicial de una tienda: el correo es obligatorio.</summary>
    public static StoreCheckoutFields Default => new(EmailRequired: true);
}
