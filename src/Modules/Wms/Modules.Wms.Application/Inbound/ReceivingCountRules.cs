using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>
/// Las reglas de un conteo del spec T3a §6.2 que miran el catálogo, el perfil y los lotes: variante conocida y física, seguimiento (la serie,
/// spec serie §6.1), lote y vencimiento, el vencimiento de un lote que ya existe y los decimales de la unidad base. Las corre el conteo
/// normal al contar y, para un conteo tardío (que se guarda sin validar), <see cref="ReceivingIncidentResolver"/> al aceptarlo en el stock.
/// </summary>
public sealed class ReceivingCountRules(
    IWmsCatalogReader catalog, IVariantProfileRepository profiles, ILotRepository lots, ISerialUnitRepository serialUnits)
{
    public async Task EnsureValidAsync(
        Guid tenantId,
        Guid ownerId,
        Guid variantId,
        decimal delta,
        string? lotCode,
        DateOnly? expiresOn,
        bool lotUnknown,
        CancellationToken cancellationToken,
        string? serial = null)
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
            await EnsureSerialAsync(tenantId, variantId, delta, lotCode, expiresOn, lotUnknown, serial, cancellationToken);
            return;
        }

        if (serial is not null)
        {
            throw new SerialException(WmsErrorCodes.SerialNotAllowed, "Este producto no se controla por serie: no escanees series.", [serial]);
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

    // T3b §5.4 (spec serie §6.1): una serie por conteo, que cuenta (+1) o deshace (-1) una unidad, sin lote. Una serie que ya está en una
    // ubicación física del tenant no se cuenta (aviso temprano; la autoridad es el ledger al confirmar); una devuelta o dada de baja sí.
    private async Task EnsureSerialAsync(
        Guid tenantId,
        Guid variantId,
        decimal delta,
        string? lotCode,
        DateOnly? expiresOn,
        bool lotUnknown,
        string? serial,
        CancellationToken cancellationToken)
    {
        if (serial is null)
        {
            throw new WmsDomainException(WmsErrorCodes.SerialRequired, "Este producto se controla por serie: escanea la serie.");
        }

        if (delta is not (1m or -1m))
        {
            throw new SerialException(
                WmsErrorCodes.SerialCountMismatch, "Cada serie cuenta una unidad: escanéala una por una.", [serial]);
        }

        if (!string.IsNullOrWhiteSpace(lotCode) || expiresOn is not null || lotUnknown)
        {
            throw new WmsDomainException(WmsErrorCodes.LotNotAllowed, "Este producto se controla por serie, no por lote.");
        }

        if (delta < 0m)
        {
            return;
        }

        var existing = await serialUnits.FindAsync(tenantId, variantId, [serial], cancellationToken);
        if (existing.Count == 0)
        {
            return;
        }

        var reentry = await serialUnits.ReentryLocationsAsync(tenantId, [existing[0].CurrentLocationId], cancellationToken);
        if (reentry.Count == 0)
        {
            throw new SerialException(WmsErrorCodes.SerialAlreadyInStock, "Esa serie ya está en el inventario: revisa el número.", [serial]);
        }
    }
}
