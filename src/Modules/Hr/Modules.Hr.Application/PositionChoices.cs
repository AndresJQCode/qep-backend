using System.Text.Json;
using BuildingBlocks.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// Lee <c>reportsToId</c> y <c>examFrequencyMonths</c> del cuerpo de un cargo: ausente conserva lo guardado, <c>null</c> lo quita y un
/// valor lo pone. Los errores llevan la clave del campo para que la pantalla marque el input.
/// </summary>
internal static class PositionChoices
{
    public static JsonFieldChoice<Guid> ReportsTo(JsonElement value)
    {
        // Guid.Empty pasa acá y lo rechaza el árbol, con el mismo código que un cargo que no existe.
        if (!JsonFieldChoice.TryRead(
                value,
                JsonValueKind.String,
                static (JsonElement text, out Guid id) => text.TryGetGuid(out id),
                out var choice))
        {
            throw PositionReportsToErrors.Invalid();
        }

        return choice;
    }

    public static JsonFieldChoice<int> ExamFrequency(JsonElement value)
    {
        if (!JsonFieldChoice.TryRead(
                value,
                JsonValueKind.Number,
                static (JsonElement number, out int months) =>
                    number.TryGetInt32(out months)
                    && months is >= Position.MinExamFrequencyMonths and <= Position.MaxExamFrequencyMonths,
                out var choice))
        {
            throw new HrDomainException(
                HrErrorCodes.ExamFrequencyInvalid,
                $"The exam frequency must be between {Position.MinExamFrequencyMonths} and {Position.MaxExamFrequencyMonths} months.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["examFrequencyMonths"] = ["La periodicidad va de 1 a 36 meses."],
                });
        }

        return choice;
    }
}
