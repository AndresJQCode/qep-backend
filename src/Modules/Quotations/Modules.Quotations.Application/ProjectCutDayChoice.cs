using System.Text.Json;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Lo que el cuerpo del precio dice del <c>cutDay</c> (tarjeta 637), como <see cref="OperationCityChoices"/> con la ciudad: ausente
/// conserva el guardado (<see cref="Keeps"/>), <c>null</c> es el último día del mes y un entero es ese día. Lo que no es un entero
/// (un texto, un decimal, un booleano) no se lee, y el validador lo marca en <c>cutDay</c>. El rango de 1 a 28 no se comprueba
/// aquí: es del validador y del dominio.
/// </summary>
internal readonly record struct ProjectCutDayChoice(bool Keeps, int? Day)
{
    /// <summary>Como <see cref="TryRead"/>, pero un valor que no se lee lanza: así el corte guardado nunca se borra en silencio
    /// si algún día esto se llama sin que el validador lo haya marcado antes.</summary>
    public static ProjectCutDayChoice Read(JsonElement value) =>
        TryRead(value, out var choice)
            ? choice
            : throw new QuotationsDomainException(
                "quotation.project.cut_day_invalid",
                "The cut day must be an integer or null.");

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
