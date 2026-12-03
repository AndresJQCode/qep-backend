namespace Modules.Wms.Domain.Shifts;

/// <summary>
/// Spec 2026-12-01 §4.2: la zona de un horario se valida igual que <c>Tenant.ValidateTimeZone</c> (<c>FindSystemTimeZoneById</c> y
/// <c>HasIanaId</c>: la consola dibuja las horas con <c>Intl.DateTimeFormat</c>, que sólo acepta IANA) y se guarda el id que devuelve
/// <see cref="TimeZoneInfo"/>. Repetida aquí porque el dominio de Wms no ve el de Tenancy.
/// </summary>
public static class ShiftTimeZones
{
    public const int MaxLength = 64;

    public static bool TryNormalize(string? value, out string? id)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > MaxLength)
        {
            return false;
        }

        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(value.Trim());
            if (!zone.HasIanaId)
            {
                return false;
            }

            id = zone.Id;
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }
}
