using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec serie §6.7 (D-1): las series del ajuste manual. Al proponer es un aviso temprano, sin bloquear y con el texto que falló: una baja
/// pide cada serie suelta en la ubicación y el estado de la línea, del dueño del ajuste; un alta acepta una serie desconocida (se registra al
/// contabilizar) o una que está en una ubicación virtual (vuelve a entrar), y rechaza la que está en una física con
/// <c>wms.serial.already_in_stock</c>: si está en otro bin se mueve con un <c>Move</c>, no se ajusta. Al contabilizar resuelve los textos a
/// series y registra en <c>ADJUSTMENT</c> las desconocidas de un alta; la autoridad es el ledger, que bloquea las filas y vuelve a mirar el
/// origen (la re-entrada desde <c>ADJUSTMENT</c> la acepta por el motivo <c>Adjustment</c>).
/// </summary>
public sealed class AdjustmentSerials(IVariantProfileRepository profiles, ISerialUnitRepository serialUnits, SerialResolver resolver)
{
    public async Task CheckAsync(Guid tenantId, Guid ownerId, IReadOnlyList<AdjustmentLine> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lines);

        // La misma serie en dos líneas del ajuste: el ledger la rechazaría al contabilizar, aquí se dice al proponer.
        var repeated = lines
            .SelectMany(line => line.Serials.Select(serial => (line.VariantId, Serial: serial)))
            .GroupBy(item => item)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key.Serial)
            .ToArray();
        if (repeated.Length > 0)
        {
            throw new SerialException(WmsErrorCodes.SerialDuplicate, "La misma serie va en dos líneas del ajuste.", repeated);
        }

        foreach (var line in lines)
        {
            await CheckLineAsync(tenantId, ownerId, line, cancellationToken);
        }
    }

    /// <summary>Por id de línea, las series de las líneas que las traen, en el orden de la línea. Registra (sin guardar) las desconocidas de un
    /// alta en la ubicación <c>ADJUSTMENT</c>, con el estado de la línea: el ledger las mueve al destino en el mismo lote.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> ResolveForPostingAsync(
        Adjustment adjustment, Location adjustmentLocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        ArgumentNullException.ThrowIfNull(adjustmentLocation);

        var result = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var line in adjustment.Lines.Where(line => line.Serials.Count > 0))
        {
            var found = (await serialUnits.FindAsync(adjustment.TenantId, line.VariantId, line.Serials, cancellationToken))
                .ToDictionary(unit => unit.Serial, StringComparer.Ordinal);
            var missing = line.Serials.Where(serial => !found.ContainsKey(serial)).ToArray();
            if (missing.Length > 0 && line.QuantityDelta < 0)
            {
                throw new SerialException(WmsErrorCodes.SerialUnknown, "No conocemos esa serie: revisa el número.", missing);
            }

            foreach (var serial in missing)
            {
                var unit = SerialUnit.Register(
                    adjustment.TenantId, adjustment.OwnerId.Value, line.VariantId, serial, adjustmentLocation.Id.Value, line.Status);
                serialUnits.Add(unit);
                found[serial] = unit;
            }

            result[line.Id] = [.. line.Serials.Select(serial => found[serial].Id)];
        }

        return result;
    }

    private async Task CheckLineAsync(Guid tenantId, Guid ownerId, AdjustmentLine line, CancellationToken cancellationToken)
    {
        var quantity = Math.Abs(line.QuantityDelta);
        if (line.QuantityDelta < 0)
        {
            var origin = new StockKey(ownerId, line.LocationId.Value, line.VariantId, line.LotId?.Value, line.Status);
            await resolver.ResolveAsync(tenantId, origin, quantity, line.Serials, cancellationToken);
            return;
        }

        var profile = await profiles.FindAsync(tenantId, line.VariantId, cancellationToken);
        if (profile?.Tracking != TrackingPolicy.Serial)
        {
            if (line.Serials.Count > 0)
            {
                throw new SerialException(WmsErrorCodes.SerialNotAllowed, "Este producto no se controla por serie: no escanees series.", line.Serials);
            }

            return;
        }

        if (line.Serials.Count == 0)
        {
            throw new WmsDomainException(WmsErrorCodes.SerialRequired, "Este producto se controla por serie: escanea la serie.");
        }

        var found = await serialUnits.FindAsync(tenantId, line.VariantId, line.Serials, cancellationToken);
        var reentry = await serialUnits.ReentryLocationsAsync(
            tenantId, [.. found.Select(unit => unit.CurrentLocationId).Distinct()], cancellationToken);
        var inStock = found.Where(unit => !reentry.Contains(unit.CurrentLocationId)).Select(unit => unit.Serial).ToArray();
        if (inStock.Length > 0)
        {
            throw new SerialException(
                WmsErrorCodes.SerialAlreadyInStock, "Esa serie ya está en el inventario: si está en otro lugar, muévela en vez de ajustarla.", inStock);
        }
    }
}
