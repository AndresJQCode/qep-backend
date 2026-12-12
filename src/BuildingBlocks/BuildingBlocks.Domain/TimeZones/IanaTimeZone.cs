using System.Diagnostics.CodeAnalysis;

namespace BuildingBlocks.Domain.TimeZones;

/// <summary>
/// La zona horaria IANA que comparten Tenancy, Wms y Cotizaciones. <c>FindSystemTimeZoneById</c> también resuelve ids de Windows
/// («SA Pacific Standard Time»), pero la consola dibuja las horas con <c>Intl.DateTimeFormat</c>, que sólo acepta IANA; por eso se exige
/// <see cref="TimeZoneInfo.HasIanaId"/> y se guarda el id que devuelve <see cref="TimeZoneInfo"/>.
/// </summary>
public static class IanaTimeZone
{
    /// <summary>Normaliza un id IANA. Vacío, un id de Windows, uno desconocido o con datos de zona dañados del sistema dan <c>false</c>.</summary>
    public static bool TryNormalize(string? value, [NotNullWhen(true)] out string? id) =>
        TryNormalize(value, out id, TimeZoneInfo.FindSystemTimeZoneById);

    // Los datos de zona dañados no se pueden provocar de forma portable: la prueba simula el borde del sistema por acá.
    internal static bool TryNormalize(
        string? value, [NotNullWhen(true)] out string? id, Func<string, TimeZoneInfo> findSystemTimeZone)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            var zone = findSystemTimeZone(value.Trim());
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
