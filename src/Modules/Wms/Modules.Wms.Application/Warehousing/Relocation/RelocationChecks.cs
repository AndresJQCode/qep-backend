using Modules.Wms.Domain.Warehousing;
using Rejection = Modules.Wms.Domain.Warehousing.RelocationErrorCodes.Rejection;

namespace Modules.Wms.Application;

/// <summary>
/// Las reglas que siempre se cumplen (spec 2026-12-07 §6.6) y no se apagan. Es la única definición de «válido»: corre al calcular y al
/// revalidar en la aprobación. Gana la primera que falla, en el orden del contrato.
/// </summary>
internal static class RelocationChecks
{
    /// <summary>El origen: nada apartado y ninguna línea abierta que toque ese contenido.</summary>
    public static string? CheckSource(RelocationContent content, RelocationOpenLines openLines)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(openLines);

        // Una línea de placa no trae variante: la que sale de la ubicación puede llevarse cualquier cosa de allí.
        var busy = content.Reserved > 0
            || openLines.From(content.LocationId)
                .Any(line => line.VariantId == content.VariantId || line.HandlingUnitId is not null)
            || openLines.To(content.LocationId).Any(line => line.VariantId == content.VariantId);

        return busy ? Rejection.HandlingUnitHasOpenTask : null;
    }

    /// <summary>El destino: libre de tareas y activo, compatible con la clase de la variante, vacío y con capacidad.</summary>
    public static string? CheckTarget(
        RelocationBin target, decimal units, RelocationVariantFact? variant, RelocationOpenLines openLines)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (IsTargetBlocked(target, openLines))
        {
            return Rejection.DestinationBlocked;
        }

        if (!AdmitsClass(target.StorageClasses, variant?.StorageClass))
        {
            return Rejection.StorageClassMismatch;
        }

        // Un límite o una medida desconocidos no bloquean: la comparación con null es falsa.
        var full = target.HasStock
            || target.HasHandlingUnit
            || target.MaxUnits < units
            || target.MaxWeightKg < units * variant?.WeightKg
            || target.MaxVolumeM3 < units * variant?.VolumeM3;

        return full ? Rejection.DestinationFull : null;
    }

    /// <summary>El primer punto de <see cref="CheckTarget"/>, que la aprobación repite con la numeración de tareas tomada.</summary>
    public static bool IsTargetBlocked(RelocationBin target, RelocationOpenLines openLines)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(openLines);

        return target.Status != LocationStatus.Active
            || openLines.From(target.Id).Any()
            || openLines.To(target.Id).Any();
    }

    /// <summary>La misma comparación de <c>PutawayRanker</c>: con clase, una ubicación que lista otras no la admite; sin clase nadie
    /// se excluye.</summary>
    public static bool AdmitsClass(IReadOnlyList<string> storageClasses, string? storageClass)
    {
        ArgumentNullException.ThrowIfNull(storageClasses);
        var wanted = string.IsNullOrWhiteSpace(storageClass) ? null : storageClass.Trim();

        return wanted is null
            || storageClasses.Count == 0
            || storageClasses.Any(value => string.Equals(value.Trim(), wanted, StringComparison.OrdinalIgnoreCase));
    }
}
