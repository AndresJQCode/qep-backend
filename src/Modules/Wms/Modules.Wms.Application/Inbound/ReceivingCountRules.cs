using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>
/// Las reglas de un conteo del spec T3a §6.2 que miran el catálogo, el perfil y los lotes: variante conocida y física, seguimiento (la serie
/// todavía no se recibe), lote y vencimiento, el vencimiento de un lote que ya existe y los decimales de la unidad base. Las corre el conteo
/// normal al contar y, para un conteo tardío (que se guarda sin validar), <see cref="ReceivingIncidentResolver"/> al aceptarlo en el stock.
/// </summary>
public sealed class ReceivingCountRules(IWmsCatalogReader catalog, IVariantProfileRepository profiles, ILotRepository lots)
{
    public async Task EnsureValidAsync(
        Guid tenantId,
        Guid ownerId,
        Guid variantId,
        decimal delta,
        string? lotCode,
        DateOnly? expiresOn,
        bool lotUnknown,
        CancellationToken cancellationToken)
    {
        var snapshot = (await catalog.GetVariantsAsync(tenantId, [variantId], cancellationToken)).SingleOrDefault()
            ?? throw new WmsDomainException(WmsErrorCodes.ProfileVariantUnknown, $"Variant '{variantId}' is not known to the catalog.");
        if (snapshot.Kind != BuildingBlocks.Domain.Catalog.ProductKind.Physical)
        {
            throw new WmsDomainException(WmsErrorCodes.InboundNotPhysical, "Un servicio no se recibe: no es un producto físico.");
        }

        var profile = await profiles.GetOrCreateDefaultAsync(tenantId, variantId, cancellationToken);
        if (profile.Tracking == TrackingPolicy.Serial)
        {
            throw new WmsDomainException(
                WmsErrorCodes.SerialRequired, "Este producto se controla por serie y todavía no se puede recibir con el WMS.");
        }

        var code = string.IsNullOrWhiteSpace(lotCode) ? null : lotCode.Trim();
        if (profile.Tracking == TrackingPolicy.Lot && !lotUnknown)
        {
            if (code is null)
            {
                throw new WmsDomainException(WmsErrorCodes.LotRequired, "Este producto se controla por lote: indica el lote.");
            }

            // Sólo un producto por lote guarda su vencimiento en el lote (un lote es lo que lo lleva).
            if (profile.TracksExpiry && expiresOn is null)
            {
                throw new WmsDomainException(WmsErrorCodes.LotExpiryRequired, "Este producto controla vencimiento: indica la fecha de vencimiento.");
            }
        }

        if (profile.Tracking == TrackingPolicy.None && (code is not null || expiresOn is not null || lotUnknown))
        {
            throw new WmsDomainException(WmsErrorCodes.LotNotAllowed, "Este producto no se controla por lote.");
        }

        if (code is not null)
        {
            var existing = await lots.FindAsync(tenantId, ownerId, variantId, code, cancellationToken);
            if (existing is not null && existing.ExpirationDate != expiresOn)
            {
                throw new WmsDomainException(
                    WmsErrorCodes.LotExpiryMismatch, "El lote ya existe con otra fecha de vencimiento.");
            }
        }

        var amount = Math.Abs(delta);
        if (decimal.Round(amount, profile.BaseUomPrecision) != amount)
        {
            throw new WmsDomainException(
                WmsErrorCodes.UomPrecisionExceeded,
                $"La cantidad admite como máximo {profile.BaseUomPrecision} decimales para esta variante.");
        }
    }
}
