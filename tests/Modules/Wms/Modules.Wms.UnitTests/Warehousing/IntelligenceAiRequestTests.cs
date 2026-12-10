using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §7.1 y §7.3: la fila del registro y sus invariantes.</summary>
public sealed class IntelligenceAiRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static IntelligenceAiRequest Start(
        IntelligenceAiKind kind = IntelligenceAiKind.Recommendation, string? question = null, Guid? proposalId = null) =>
        IntelligenceAiRequest.Start(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), kind, Guid.NewGuid(), question, proposalId, Now);

    private static void Complete(IntelligenceAiRequest request, IntelligenceAiStatus status, string? answerJson, string? errorCode = null) =>
        request.Complete(status, answerJson, errorCode, "anthropic", "claude-x", 10, 20, Now.AddSeconds(3));

    [Fact]
    public void StartIsPendingWithoutAnswer()
    {
        var request = Start();

        Assert.Equal(IntelligenceAiStatus.Pending, request.Status);
        Assert.Equal(IntelligenceAiKind.Recommendation, request.Kind);
        Assert.Equal(Now, request.CreatedAt);
        Assert.Null(request.CompletedAt);
        Assert.Null(request.Answer);
        Assert.Null(request.ErrorCode);
        Assert.Null(request.Provider);
        Assert.Null(request.Model);
        Assert.Null(request.InputTokens);
        Assert.Null(request.OutputTokens);
    }

    [Fact]
    public void OnlyAQuestionCarriesTextAndOnlyAnExplanationAProposal()
    {
        var proposalId = Guid.NewGuid();

        Assert.Equal("¿Cómo va?", Start(IntelligenceAiKind.Question, question: "¿Cómo va?").Question);
        Assert.Equal(proposalId, Start(IntelligenceAiKind.Explanation, proposalId: proposalId).ProposalId);
        Assert.Throws<ArgumentException>(() => Start(IntelligenceAiKind.Question));
        Assert.Throws<ArgumentException>(() => Start(IntelligenceAiKind.Question, question: "  "));
        Assert.Throws<ArgumentException>(() => Start(IntelligenceAiKind.Question, question: new string('a', 501)));
        Assert.Throws<ArgumentException>(() => Start(IntelligenceAiKind.Recommendation, question: "hola"));
        Assert.Throws<ArgumentException>(() => Start(IntelligenceAiKind.Explanation));
        Assert.Throws<ArgumentException>(() => Start(IntelligenceAiKind.Recommendation, proposalId: proposalId));
        Assert.Throws<ArgumentException>(() => Start(IntelligenceAiKind.Question, question: "hola", proposalId: proposalId));
    }

    [Fact]
    public void CompletingOkNeedsTheAnswerAndOtherStatusesForbidIt()
    {
        var ok = Start();
        Complete(ok, IntelligenceAiStatus.Ok, """{"explanation":["x"]}""");

        Assert.Equal(IntelligenceAiStatus.Ok, ok.Status);
        Assert.Equal("""{"explanation":["x"]}""", ok.Answer);
        Assert.Equal("anthropic", ok.Provider);
        Assert.Equal("claude-x", ok.Model);
        Assert.Equal(10, ok.InputTokens);
        Assert.Equal(20, ok.OutputTokens);
        Assert.Equal(Now.AddSeconds(3), ok.CompletedAt);

        var failed = Start();
        Complete(failed, IntelligenceAiStatus.ProviderFailed, null, "ai.provider.unavailable");

        Assert.Equal("ai.provider.unavailable", failed.ErrorCode);
        Assert.Null(failed.Answer);
        Assert.Throws<ArgumentException>(() => Complete(Start(), IntelligenceAiStatus.Ok, null));
        Assert.Throws<ArgumentException>(() => Complete(Start(), IntelligenceAiStatus.Ok, "{}", "x"));
        Assert.Throws<ArgumentException>(() => Complete(Start(), IntelligenceAiStatus.InvalidAnswer, "{}"));
    }

    [Fact]
    public void ARequestCompletesOnce()
    {
        var request = Start();

        Assert.Throws<InvalidOperationException>(() => Complete(request, IntelligenceAiStatus.Pending, null));
        Complete(request, IntelligenceAiStatus.RateLimited, null);
        Assert.Throws<InvalidOperationException>(() => Complete(request, IntelligenceAiStatus.Ok, "{}"));
        Assert.Equal(IntelligenceAiStatus.RateLimited, request.Status);
    }

    [Fact]
    public void TheErrorCodesAreTheOnesOfTheContract()
    {
        Assert.Equal("wms.intelligence.ai_unavailable", IntelligenceAiErrorCodes.AiUnavailable);
        Assert.Equal("wms.intelligence.ai_rate_limited", IntelligenceAiErrorCodes.AiRateLimited);
        Assert.Equal("wms.intelligence.ai_invalid_answer", IntelligenceAiErrorCodes.AiInvalidAnswer);
        Assert.Equal("wms.intelligence.ai_provider_failed", IntelligenceAiErrorCodes.AiProviderFailed);
        Assert.Equal("wms.relocation.ai_request_invalid", IntelligenceAiErrorCodes.RelocationAiRequestInvalid);
    }
}
