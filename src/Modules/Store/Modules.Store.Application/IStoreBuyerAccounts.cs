namespace Modules.Store.Application;

/// <summary>
/// Lo que el pedido necesita de las cuentas de comprador, sin ver Buyers (D2): el adaptador vive en Bootstrapper.
/// </summary>
public interface IStoreBuyerAccounts
{
    /// <summary>El hash con el hasher de las cuentas; se calcula antes de guardar nada para que la contraseña nunca se persista.</summary>
    string HashPassword(string password);

    /// <summary>
    /// Reemplaza el perfil guardado del comprador de la sesión con los bloques del pedido (<c>shippingSameAsBilling</c> = sin envío).
    /// Con <paramref name="keepSavedShipping"/> (recoger en tienda) el envío guardado y <c>shippingSameAsBilling</c> no cambian.
    /// <c>false</c> si la sesión no sirve en ese host: ausente, vencida, de otro host o de una cuenta borrada.
    /// </summary>
    /// <param name="host">El host de la tienda ya normalizado.</param>
    Task<bool> ReplaceProfileAsync(
        string host,
        string? sessionToken,
        PublicBillingInput billing,
        PublicShippingInput? shipping,
        bool keepSavedShipping,
        CancellationToken cancellationToken);

    /// <summary>
    /// La cuenta de la sesión del comprador, para dejarla en el pedido. <c>null</c> si la sesión no sirve en ese host: ausente,
    /// vencida, de otro host o de una cuenta borrada. No escribe nada en el pedido; en Buyers puede refrescar la sesión.
    /// </summary>
    /// <param name="host">El host de la tienda ya normalizado.</param>
    Task<Guid?> ResolveAccountIdAsync(string host, string? sessionToken, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-15 §3.1: la cuenta <b>verificada</b> cuyo correo es el de facturación del pedido, normalizado con la regla de la
    /// cuenta. <c>null</c> si el correo no normaliza, si no hay cuenta o si está sin verificar: una cuenta sin verificar no prueba que
    /// el correo sea de quien la creó.
    /// </summary>
    Task<Guid?> FindVerifiedAccountIdAsync(string email, CancellationToken cancellationToken);
}
