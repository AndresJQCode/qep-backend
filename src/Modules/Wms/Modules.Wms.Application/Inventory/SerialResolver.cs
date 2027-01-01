using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>
/// Spec serie §5.5: resuelve los textos que escanea la app a las series de una entrada del ledger, sin bloquear, para responder temprano y
/// con el texto que falló (D-6: la extensión <c>serials</c>). La autoridad sigue siendo el ledger, que bloquea las filas y vuelve a verificar
/// el origen. Una serie de otro tenant no se encuentra: es <c>wms.serial.unknown</c> (no hay id de serie en ninguna ruta, así que no aplica el
/// 403/404).
/// </summary>
public sealed class SerialResolver(IVariantProfileRepository profiles, ISerialUnitRepository serialUnits)
{
    /// <summary>A lo sumo tantas series por petición (lo mismo que un lote del ledger).</summary>
    public const int MaxPerRequest = LedgerBatch.MaxEntries;

    /// <summary>Las series de <paramref name="quantity"/> unidades que salen de <paramref name="from"/>, en el orden escaneado. Vacío para una
    /// variante sin serie (que no puede traerlas).</summary>
    public async Task<IReadOnlyList<Guid>> ResolveAsync(
        Guid tenantId, StockKey from, decimal quantity, IReadOnlyList<string>? serials, CancellationToken cancellationToken)
    {
        var scanned = (serials ?? []).Select(serial => serial.Trim()).ToArray();
        var profile = await profiles.FindAsync(tenantId, from.VariantId, cancellationToken);
        if (profile?.Tracking != TrackingPolicy.Serial)
        {
            return scanned.Length == 0
                ? []
                : throw new SerialException(WmsErrorCodes.SerialNotAllowed, "Este producto no se controla por serie: no escanees series.", scanned);
        }

        if (scanned.Length == 0)
        {
            throw new WmsDomainException(WmsErrorCodes.SerialRequired, "Este producto se controla por serie: escanea la serie.");
        }

        var repeated = scanned.GroupBy(serial => serial, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
        if (repeated.Length > 0)
        {
            throw new SerialException(WmsErrorCodes.SerialDuplicate, "Escaneaste la misma serie dos veces.", repeated);
        }

        if (scanned.Length != quantity)
        {
            throw new SerialException(
                WmsErrorCodes.SerialCountMismatch, $"Escaneaste {scanned.Length} series para {quantity:0.######} unidades.", scanned);
        }

        var found = (await serialUnits.FindAsync(tenantId, from.VariantId, scanned, cancellationToken))
            .ToDictionary(unit => unit.Serial, StringComparer.Ordinal);
        var unknown = scanned.Where(serial => !found.ContainsKey(serial)).ToArray();
        if (unknown.Length > 0)
        {
            throw new SerialException(WmsErrorCodes.SerialUnknown, "No conocemos esa serie: revisa el número.", unknown);
        }

        var elsewhere = scanned.Where(serial => !IsAt(found[serial], from)).ToArray();
        if (elsewhere.Length > 0)
        {
            throw new SerialException(
                WmsErrorCodes.SerialNotAtLocation, "Esa serie no está donde dice la tarea: revisa de dónde la sacas.", elsewhere);
        }

        return [.. scanned.Select(serial => found[serial].Id)];
    }

    private static bool IsAt(SerialUnit unit, StockKey key) =>
        unit.OwnerId == key.OwnerId
        && unit.CurrentLocationId == key.LocationId
        && unit.Status == key.Status
        && unit.HandlingUnitId == key.HandlingUnitId;
}

/// <summary>Spec serie §5.5: cada texto escaneado se recorta; vacío o de más de 128 caracteres es del campo (<c>validation.failed</c> con el
/// mapa <c>errors</c>), y a lo sumo <see cref="SerialResolver.MaxPerRequest"/> por petición.</summary>
public static class SerialValidationExtensions
{
    /// <summary>La lista como la lleva el comando: cada serie recortada. Un elemento nulo del cuerpo queda vacío, para que lo atrape
    /// <see cref="MustBeSerials{T}"/>.</summary>
    public static IReadOnlyList<string>? Trimmed(this IReadOnlyList<string>? serials) =>
        serials is null ? null : [.. serials.Select(serial => serial?.Trim() ?? string.Empty)];

    public static IRuleBuilderOptions<T, IReadOnlyList<string>?> MustBeSerials<T>(this IRuleBuilder<T, IReadOnlyList<string>?> rule) =>
        rule.Must(serials => serials is null
                || (serials.Count <= SerialResolver.MaxPerRequest
                    && serials.All(serial => !string.IsNullOrWhiteSpace(serial) && serial.Trim().Length <= SerialUnit.MaxLength)))
            .WithMessage($"Each serial is not empty and has at most {SerialUnit.MaxLength} characters, at most {SerialResolver.MaxPerRequest} per request.")
            .Must(serials => serials is null || serials.All(TextRules.HasNoNullCharacter))
            .WithMessage("Una serie tiene un carácter no válido.");
}
