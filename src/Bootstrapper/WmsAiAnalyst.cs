using Modules.Ai.Application;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Ai → Wms (puerto <see cref="IWarehouseAiAnalyst"/>), spec 2026-12-07 (reubicación asistida por IA) §6.1. Vive acá y no en ninguno de los
/// dos módulos: ninguno referencia al otro (<c>WmsLayerTests</c>, <c>AiLayerTests</c>) y el composition root es el único lugar donde ese
/// acoplamiento es legítimo. Copia campo a campo; el resultado se traduce por el nombre del enum.
/// </summary>
internal sealed class WmsAiAnalyst(IAiStructuredAnalysis analysis) : IWarehouseAiAnalyst
{
    public async Task<WarehouseAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var availability = await analysis.DescribeAsync(tenantId, cancellationToken);
        return new WarehouseAiAvailability(availability.Available, availability.Reason);
    }

    public async Task<WarehouseAiResult> AnalyzeAsync(WarehouseAiAsk ask, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var result = await analysis.AnalyzeAsync(
            new AiAnalysisRequest(
                ask.TenantId, ask.Purpose, ask.Instructions, ask.InputJson, ask.Question, ask.OutputSchemaJson),
            cancellationToken);
        return new WarehouseAiResult(
            Enum.Parse<WarehouseAiOutcome>(result.Outcome.ToString()),
            result.OutputJson,
            result.Reason,
            result.RetryAfter,
            result.Provider,
            result.Model,
            result.InputTokens,
            result.OutputTokens);
    }
}
