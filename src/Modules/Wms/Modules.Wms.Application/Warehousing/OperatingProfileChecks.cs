using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Las comprobaciones puras del perfil operativo que tienen su propio código de error (spec 2026-12-07 §5.2, pasos 2 y 3):
/// corren sin base, antes de abrir la transacción.</summary>
internal static class OperatingProfileChecks
{
    /// <summary>Los índices de cada corte repetido, a partir de la segunda aparición. La igualdad es por texto: <c>HH:mm</c> exige
    /// dos dígitos, así que <c>"7:00"</c> ni siquiera llega acá.</summary>
    public static IReadOnlyList<int> CutoffDuplicates(IReadOnlyList<string> cutoffTimes)
    {
        ArgumentNullException.ThrowIfNull(cutoffTimes);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var repeated = new List<int>();
        for (var index = 0; index < cutoffTimes.Count; index++)
        {
            if (!seen.Add(cutoffTimes[index]))
            {
                repeated.Add(index);
            }
        }

        return repeated;
    }

    /// <summary>El mensaje de <c>profile.goals</c> si no es exactamente una permutación de los siete objetivos (falta uno, sobra uno,
    /// uno desconocido o uno repetido); <c>null</c> si está completa, en cualquier orden.</summary>
    public static string? GoalsProblem(IReadOnlyList<string>? goals)
    {
        if (goals is not null
            && goals.Count == OperatingProfileCatalog.Goals.Count
            && goals.ToHashSet(StringComparer.Ordinal).SetEquals(OperatingProfileCatalog.Goals))
        {
            return null;
        }

        var all = string.Join(", ", OperatingProfileCatalog.Goals.Select(key => OperatingProfileCatalogTexts.Goals[key]));
        return $"Ordena los {OperatingProfileCatalog.Goals.Count} objetivos, sin repetir ni dejar ninguno fuera: {all}.";
    }
}
