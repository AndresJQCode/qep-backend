using BuildingBlocks.Domain.TimeZones;

namespace Modules.Wms.Domain.Shifts;

/// <summary>
/// Spec 2026-12-01 §4.2: la zona de un horario se valida igual que <c>Tenant.ValidateTimeZone</c>, con <see cref="IanaTimeZone"/> (sólo
/// IANA: la consola dibuja las horas con <c>Intl.DateTimeFormat</c>) y se guarda el id que devuelve <see cref="TimeZoneInfo"/>. Suma el
/// tope de <see cref="MaxLength"/>, que es el largo de la columna en Wms.
/// </summary>
public static class ShiftTimeZones
{
    public const int MaxLength = 64;

    public static bool TryNormalize(string? value, out string? id)
    {
        id = null;
        // El tope es el largo de la columna en Wms, no de IANA: por eso vive acá y no en IanaTimeZone.
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > MaxLength)
        {
            return false;
        }

        return IanaTimeZone.TryNormalize(value, out id);
    }
}
