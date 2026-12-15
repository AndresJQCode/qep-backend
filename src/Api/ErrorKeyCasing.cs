using System.Text.Json;

namespace Api;

/// <summary>
/// Normaliza las claves del mapa <c>errors</c> del 422 a camelCase, por segmento, igual que el cuerpo JSON que el cliente mandó
/// (<c>JsonSerializerDefaults.Web</c>): <c>Variants[0].Pricing</c> pasa a <c>variants[0].pricing</c>. Se aplica una sola vez, en
/// <see cref="ApiExceptionHandler"/>, para toda falla de FluentValidation y todo <c>IHasFieldErrors</c>, sin que cada validador
/// repita <c>OverridePropertyName</c>.
/// </summary>
internal static class ErrorKeyCasing
{
    public static string ToCamelCasePath(string key)
    {
        if (key.Length == 0)
        {
            return key;
        }

        // Un segmento sin ninguna minúscula (COP, USD) es un dato —la clave de un diccionario que el cliente mandó tal cual—, no una
        // propiedad: la política de nombres lo bajaría a «cop». Lo demás sigue a System.Text.Json, que sólo baja el tramo inicial de
        // mayúsculas y para antes del corchete (Items[0] → items[0], [0] queda igual, IDNumber → idNumber).
        return string.Join('.', key.Split('.').Select(segment =>
            segment.Any(char.IsLower) ? JsonNamingPolicy.CamelCase.ConvertName(segment) : segment));
    }
}
