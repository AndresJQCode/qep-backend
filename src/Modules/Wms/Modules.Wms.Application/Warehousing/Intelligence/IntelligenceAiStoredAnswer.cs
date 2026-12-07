using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// La columna <c>answer</c> del registro (spec 2026-12-07 de la IA §7.1): el DTO que se mostró, sin <c>aiRequestId</c> (es el id de la
/// fila). La escribe el runner y la leen el registro y la confirmación de una propuesta <c>AiAssisted</c>.
/// </summary>
internal static class IntelligenceAiStoredAnswer
{
    public static string Write<TAnswer>(TAnswer answer)
    {
        var node = JsonSerializer.SerializeToNode(answer, JsonSerializerOptions.Web)!.AsObject();
        node.Remove("aiRequestId");
        return node.ToJsonString();
    }

    /// <summary>Lo que salió: los párrafos y, si los hubo, los parámetros. Sin respuesta, vacío.</summary>
    public static (IReadOnlyList<string> Lines, RelocationSuggestionDto? Suggestion) Read(IntelligenceAiRequest request)
    {
        if (request.Answer is not { } json)
        {
            return ([], null);
        }

        switch (request.Kind)
        {
            case IntelligenceAiKind.Recommendation:
                var recommendation = Deserialize<RelocationRecommendationDto>(json);
                return (recommendation.Explanation, new RelocationSuggestionDto(recommendation.Params, recommendation.Rules));
            case IntelligenceAiKind.Explanation:
                return (Deserialize<RelocationExplanationDto>(json).Paragraphs, null);
            default:
                var answer = Deserialize<IntelligenceAnswerDto>(json);
                return (answer.Answer, answer.SuggestedAction);
        }
    }

    private static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!;
}
