using System.Text.Json;
using BuildingBlocks.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Lo que el cuerpo del alcance dice de la duración de una fase (tarjeta 798), como <see cref="ProjectCutDayChoice"/>: ausente
/// conserva la guardada (<see cref="Keeps"/>), <c>null</c> la borra y un entero son los días hábiles. Lo que no es un entero (un
/// texto, un decimal, un booleano) no se lee, y el validador lo marca en la fase. El rango no se comprueba aquí: es del validador y
/// del dominio.
/// </summary>
internal readonly record struct ProjectPhaseDurationChoice(bool Keeps, int? Days)
{
    /// <summary>Como <see cref="TryRead"/>, pero un valor que no se lee lanza: así la duración guardada nunca se borra en silencio
    /// si algún día esto se llama sin que el validador lo haya marcado antes.</summary>
    public static ProjectPhaseDurationChoice Read(JsonElement value) =>
        TryRead(value, out var choice)
            ? choice
            : throw new ArgumentException("The duration of a phase must be an integer or null.", nameof(value));

    public static bool TryRead(JsonElement value, out ProjectPhaseDurationChoice choice)
    {
        var read = JsonFieldChoice.TryRead(
            value,
            JsonValueKind.Number,
            static (JsonElement number, out int days) => number.TryGetInt32(out days),
            out var field);
        choice = new ProjectPhaseDurationChoice(field.Keeps, field.Value);
        return read;
    }
}
