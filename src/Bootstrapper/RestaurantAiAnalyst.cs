using Modules.Ai.Application;
using Modules.Pos.Application.Restaurant;

namespace Bootstrapper;

/// <summary>
/// Ai → Pos (puerto <see cref="IRestaurantAiAnalyst"/>), spec 980. Vive acá y no en ninguno de los dos módulos: ninguno referencia al otro
/// (<c>PosLayerTests</c>). Copia campo a campo; el resultado se traduce por el nombre del enum.
/// </summary>
internal sealed class RestaurantAiAnalyst(IAiStructuredAnalysis analysis) : IRestaurantAiAnalyst
{
    public async Task<RestaurantAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var availability = await analysis.DescribeAsync(tenantId, cancellationToken);
        return new RestaurantAiAvailability(availability.Available, availability.Reason);
    }

    public async Task<RestaurantAiResult> AnalyzeAsync(RestaurantAiAsk ask, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var result = await analysis.AnalyzeAsync(
            new AiAnalysisRequest(
                ask.TenantId, ask.Purpose, ask.Instructions, ask.InputJson, ask.Question, ask.OutputSchemaJson),
            cancellationToken);
        return new RestaurantAiResult(
            Enum.Parse<RestaurantAiOutcome>(result.Outcome.ToString()),
            result.OutputJson,
            result.Reason,
            result.RetryAfter,
            result.Provider,
            result.Model,
            result.InputTokens,
            result.OutputTokens);
    }
}
