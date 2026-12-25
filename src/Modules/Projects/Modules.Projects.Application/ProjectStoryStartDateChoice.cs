using System.Globalization;
using System.Text.Json;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Lo que el cuerpo del <c>PUT</c> de una historia dice de <c>startDate</c> (tarjeta 782): ausente conserva la guardada
/// (<see cref="Keeps"/>), <c>null</c> la borra y un texto <c>AAAA-MM-DD</c> es esa fecha. Cualquier otra cosa no se lee, y el validador la
/// marca en <c>startDate</c>.
/// </summary>
internal readonly record struct ProjectStoryStartDateChoice(bool Keeps, DateOnly? Date)
{
    /// <summary>Como <see cref="TryRead"/>, pero un valor que no se lee lanza: así la fecha guardada nunca se borra en silencio si algún
    /// día esto se llama sin que el validador lo haya marcado antes.</summary>
    public static ProjectStoryStartDateChoice Read(JsonElement value) =>
        TryRead(value, out var choice)
            ? choice
            : throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "The start date must be a yyyy-MM-dd date or null.");

    public static bool TryRead(JsonElement value, out ProjectStoryStartDateChoice choice)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Undefined:
                choice = new ProjectStoryStartDateChoice(true, null);
                return true;
            case JsonValueKind.Null:
                choice = new ProjectStoryStartDateChoice(false, null);
                return true;
            case JsonValueKind.String when TryParseDate(value, out var date):
                choice = new ProjectStoryStartDateChoice(false, date);
                return true;
            default:
                choice = default;
                return false;
        }
    }

    // El parser acepta un escape como "\ud800" (media pareja UTF-16) y GetString() es quien lanza. No hay un TryGetString: sin atraparlo
    // saldría un 500 en vez del 422 en startDate.
    private static bool TryParseDate(JsonElement value, out DateOnly date)
    {
        try
        {
            return DateOnly.TryParseExact(
                value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }
        catch (InvalidOperationException)
        {
            date = default;
            return false;
        }
    }
}
