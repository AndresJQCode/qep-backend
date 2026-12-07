using System.Text.Json;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-07 (reubicación asistida por IA) §6.6. Lo que contesta el modelo se vuelve DTO sólo si pasa los enums y los rangos de la
/// bodega; si no, <c>null</c> (= <c>InvalidAnswer</c>) y no se muestra nada. La evidencia se arma con los hechos del resumen: el modelo
/// sólo cita ids. El <c>AiRequestId</c> sale vacío: lo pone quien registra la llamada.
/// </summary>
internal static class IntelligenceAiAnswers
{
    private const int MaxParagraphs = 5;
    private const int MaxAnswerParagraphs = 6;
    private const int MaxParagraphLength = 800;
    private const int MaxEvidence = 8;

    public static RelocationRecommendationDto? TryParseRecommendation(string json, IntelligenceBrief brief) =>
        Parse(json, root =>
            Suggestion(root) is { } suggestion
            && Paragraphs(root, "explanation", MaxParagraphs) is { } explanation
            && Evidence(root, brief) is { } evidence
                ? new RelocationRecommendationDto(
                    Guid.Empty, suggestion.Params, suggestion.Rules, explanation, evidence, brief.Sources)
                : null);

    public static RelocationExplanationDto? TryParseExplanation(string json, IntelligenceBrief brief) =>
        Parse(json, root =>
            Paragraphs(root, "paragraphs", MaxParagraphs) is { } paragraphs
                ? new RelocationExplanationDto(Guid.Empty, paragraphs, brief.Sources)
                : null);

    public static IntelligenceAnswerDto? TryParseQuestion(string json, IntelligenceBrief brief) =>
        Parse(json, root =>
        {
            if (Paragraphs(root, "answer", MaxAnswerParagraphs) is not { } answer
                || Evidence(root, brief) is not { } evidence
                || !root.TryGetProperty("suggestedAction", out var action))
            {
                return null;
            }

            // Una acción inválida invalida toda la respuesta: no se muestra una a medias.
            var suggestion = action.ValueKind == JsonValueKind.Null ? null : Suggestion(action);
            return action.ValueKind != JsonValueKind.Null && suggestion is null
                ? null
                : new IntelligenceAnswerDto(Guid.Empty, answer, evidence, brief.Sources, suggestion);
        });

    private static T? Parse<T>(string json, Func<JsonElement, T?> read)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: un string con un escape UTF-16 que no forma un carácter.
            return null;
        }
    }

    // Las claves de más se ignoran.
    private static RelocationSuggestionDto? Suggestion(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !LocationRules.TryParse<RelocationObjective>(Text(element, "objective"), out var objective)
            || !LocationRules.TryParse<RelocationScope>(Text(element, "scope"), out var scope)
            || !element.TryGetProperty("maxMoves", out var moves)
            || moves.ValueKind != JsonValueKind.Number
            || !moves.TryGetInt32(out var maxMoves)
            || maxMoves is < 1 or > RelocationProposal.MaxMovesLimit
            || !element.TryGetProperty("rules", out var rules)
            || rules.ValueKind != JsonValueKind.Object
            || Flag(rules, "comfortLevelsOnly") is not { } comfortLevelsOnly
            || Flag(rules, "sameAisleOnly") is not { } sameAisleOnly)
        {
            return null;
        }

        return new RelocationSuggestionDto(
            new RelocationParamsDto(objective.ToString(), scope.ToString(), maxMoves),
            new RelocationRulesDto(comfortLevelsOnly, sameAisleOnly));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static List<string>? Paragraphs(JsonElement element, string name, int max)
    {
        if (!element.TryGetProperty(name, out var array)
            || array.ValueKind != JsonValueKind.Array
            || array.GetArrayLength() is var count && (count < 1 || count > max))
        {
            return null;
        }

        var paragraphs = new List<string>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var text = string.Concat(item.GetString()!.Where(character => character == '\n' || !char.IsControl(character))).Trim();
            if (text.Length is 0 or > MaxParagraphLength)
            {
                return null;
            }

            paragraphs.Add(text);
        }

        return paragraphs;
    }

    // Un id que no está en el resumen se descarta sin invalidar; de más de ocho, quedan los primeros ocho.
    private static List<IntelligenceEvidenceDto>? Evidence(JsonElement element, IntelligenceBrief brief)
    {
        if (!element.TryGetProperty("evidence", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var facts = brief.Facts.ToDictionary(fact => fact.Id, StringComparer.Ordinal);
        return
        [
            .. array.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .Distinct(StringComparer.Ordinal)
                .Where(facts.ContainsKey)
                .Take(MaxEvidence)
                .Select(id => new IntelligenceEvidenceDto(facts[id].Fact, facts[id].Subject, facts[id].Value, facts[id].Unit)),
        ];
    }
}
