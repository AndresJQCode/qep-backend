using Modules.Buyers.Domain;

namespace Modules.Buyers.Application;

/// <summary>
/// Crea o reemplaza el perfil guardado de una cuenta, en la unidad de trabajo del llamador. Lo comparten registro, perfil y el alta
/// desde el pedido.
/// </summary>
public sealed class BuyerProfileWriter(IBuyerProfileRepository profiles)
{
    public async Task UpsertAsync(Guid accountId, BuyerProfileDto profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // El único punto por el que pasa todo perfil guardado (registro, PUT /profile, pedido): los códigos se normalizan acá.
        var data = profile.WithNormalizedCodes().ToData();
        var existing = await profiles.FindAsync(accountId, cancellationToken);
        if (existing is null)
        {
            profiles.Add(BuyerProfile.Create(accountId, data, now));
            return;
        }

        existing.Replace(data, now);
    }

    /// <summary>
    /// Como <see cref="UpsertAsync"/>, pero la dirección de envío y <c>ShippingSameAsBilling</c> guardados se quedan como estaban;
    /// sin perfil guardado vale lo que trae <paramref name="profile"/>. Lo usa un pedido que no lleva envío (recoger en tienda).
    /// </summary>
    public async Task UpsertKeepingSavedShippingAsync(
        Guid accountId, BuyerProfileDto profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var saved = (await profiles.FindAsync(accountId, cancellationToken))?.Data.ToDto();
        await UpsertAsync(
            accountId,
            saved is null ? profile : profile with { Shipping = saved.Shipping, ShippingSameAsBilling = saved.ShippingSameAsBilling },
            now,
            cancellationToken);
    }

    public async Task ClearAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var existing = await profiles.FindAsync(accountId, cancellationToken);
        if (existing is not null)
        {
            profiles.Remove(existing);
        }
    }
}
