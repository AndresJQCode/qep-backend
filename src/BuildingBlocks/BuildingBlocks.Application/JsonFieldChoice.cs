using System.Text.Json;

namespace BuildingBlocks.Application;

/// <summary>Lee el valor cuando ya se sabe que es de la clase de JSON pedida.</summary>
public delegate bool JsonFieldReader<T>(JsonElement value, out T result);

/// <summary>
/// Lo que un cuerpo dice de un campo opcional que distingue «ausente» de <c>null</c>: ausente conserva lo guardado
/// (<see cref="Keeps"/>), <c>null</c> es una elección sin valor y un valor es ese valor. Cada módulo lo traduce a su propio tipo,
/// con sus errores y sus mensajes.
/// </summary>
public readonly record struct JsonFieldChoice<T>(bool Keeps, T? Value)
    where T : struct;

/// <summary>La única lectura «ausente, <c>null</c> o valor» de los módulos (spec 811).</summary>
public static class JsonFieldChoice
{
    /// <returns><see langword="false"/> si el valor es de otra clase de JSON o <paramref name="read"/> lo rechaza.</returns>
    public static bool TryRead<T>(
        JsonElement value, JsonValueKind kind, JsonFieldReader<T> read, out JsonFieldChoice<T> choice)
        where T : struct
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Undefined:
                choice = new JsonFieldChoice<T>(true, null);
                return true;
            case JsonValueKind.Null:
                choice = new JsonFieldChoice<T>(false, null);
                return true;
            case var actual when actual == kind && IsReadable(value) && read(value, out var result):
                choice = new JsonFieldChoice<T>(false, result);
                return true;
            default:
                choice = default;
                return false;
        }
    }

    // El parser acepta un escape como "\ud800" (media pareja UTF-16) y GetString() es quien lanza. No hay un TryGetString: sin
    // atraparlo saldría un 500 en vez del 422 del campo. El catch rodea sólo esa llamada, para no esconder un error de quien lee.
    private static bool IsReadable(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return true;
        }

        try
        {
            _ = value.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
