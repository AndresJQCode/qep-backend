using Modules.Ai.Application;
using Modules.Pos.Application.Restaurant;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 980: el adaptador entre el puerto de IA del restaurante y el análisis estructurado de Ai. Sólo
/// traduce: la disponibilidad, la elección del proveedor y la llamada los prueban las pruebas de Ai.
/// </summary>
public sealed class RestaurantAiAnalystTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();

    private readonly FakeStructuredAnalysis _analysis = new();

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "module_off")]
    [InlineData(false, "no_provider_key")]
    public async Task TheAvailabilityIsCopiedAsIs(bool available, string? reason)
    {
        _analysis.Availability = new AiAnalysisAvailability(available, reason);

        var availability = await new RestaurantAiAnalyst(_analysis).DescribeAsync(TenantId, CancellationToken.None);

        Assert.Equal(new RestaurantAiAvailability(available, reason), availability);
        Assert.Equal(TenantId, _analysis.Described);
    }

    public static TheoryData<AiAnalysisOutcome> Outcomes() => new(Enum.GetValues<AiAnalysisOutcome>());

    [Theory]
    [MemberData(nameof(Outcomes))]
    public async Task EachOutcomeMapsByName(AiAnalysisOutcome outcome)
    {
        _analysis.Result = new AiAnalysisResult(
            outcome, "{\"a\":1}", "reason", TimeSpan.FromSeconds(9), "anthropic", "claude-opus-5-5", 11, 22);

        var result = await new RestaurantAiAnalyst(_analysis).AnalyzeAsync(Ask(), CancellationToken.None);

        Assert.Equal(outcome.ToString(), result.Outcome.ToString());
        Assert.Equal(
            new RestaurantAiResult(
                result.Outcome, "{\"a\":1}", "reason", TimeSpan.FromSeconds(9), "anthropic", "claude-opus-5-5", 11, 22),
            result);
        Assert.Equal(Enum.GetNames<AiAnalysisOutcome>(), Enum.GetNames<RestaurantAiOutcome>());
    }

    [Fact]
    public async Task TheAskTravelsFieldByField()
    {
        await new RestaurantAiAnalyst(_analysis).AnalyzeAsync(Ask(), CancellationToken.None);

        Assert.Equal(
            new AiAnalysisRequest(TenantId, "restaurant.round.draft", "instrucciones", "{}", "pregunta", "{\"type\":\"object\"}"),
            _analysis.Request);
    }

    private static RestaurantAiAsk Ask() =>
        new(TenantId, "restaurant.round.draft", "instrucciones", "{}", "pregunta", "{\"type\":\"object\"}");

    private sealed class FakeStructuredAnalysis : IAiStructuredAnalysis
    {
        public AiAnalysisAvailability Availability { get; set; } = new(true, null);

        public AiAnalysisResult Result { get; set; } = new(AiAnalysisOutcome.Ok, "{}", null, null, null, null, null, null);

        public Guid? Described { get; private set; }

        public AiAnalysisRequest? Request { get; private set; }

        public Task<AiAnalysisAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Described = tenantId;
            return Task.FromResult(Availability);
        }

        public Task<AiAnalysisResult> AnalyzeAsync(AiAnalysisRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(Result);
        }
    }
}
