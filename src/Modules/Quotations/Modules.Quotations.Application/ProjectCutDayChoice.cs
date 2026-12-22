using System.Text.Json;

namespace Modules.Quotations.Application;

/// <summary>
/// Lo que el cuerpo del precio dice del <c>cutDay</c> (tarjeta 637), como <see cref="OperationCityChoices"/> con la ciudad: ausente
/// conserva el guardado (<see cref="Keeps"/>), <c>null</c> es el último día del mes y un entero es ese día. Lo que no es un entero
/// (un texto, un decimal, un booleano) no se lee, y el validador lo marca en <c>cutDay</c>. El rango de 1 a 28 no se comprueba
/// aquí: es del validador y del dominio.
/// </summary>
internal readonly record struct ProjectCutDayChoice(bool Keeps, int? Day)
{
    public static bool TryRead(JsonElement value, out ProjectCutDayChoice choice)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Undefined:
                choice = new ProjectCutDayChoice(true, null);
                return true;
            case JsonValueKind.Null:
                choice = new ProjectCutDayChoice(false, null);
                return true;
            case JsonValueKind.Number when value.TryGetInt32(out var day):
                choice = new ProjectCutDayChoice(false, day);
                return true;
            default:
                choice = default;
                return false;
        }
    }
}
