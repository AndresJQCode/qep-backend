namespace Modules.Store.Domain;

/// <summary>Los campos del checkout que el tenant puede hacer opcionales.</summary>
public sealed record StoreCheckoutFields(bool EmailRequired, bool DocumentRequired = true)
{
    /// <summary>El valor inicial de una tienda: el correo y el documento son obligatorios.</summary>
    public static StoreCheckoutFields Default => new(EmailRequired: true, DocumentRequired: true);
}
