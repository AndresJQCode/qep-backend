using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.IntelligenceAiWorld;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.7: disponibilidad, tope, registro, auditoría y errores de una llamada.</summary>
public sealed class IntelligenceAiRunnerTests
{
    private static readonly IntelligenceBrief Brief = new(
        """{"warehouse":{}}""", [new("f1", "WindowDays", null, 10m, "days")], [new("Stock", null, null, null, null)]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RelocationRecommendationDto> RunAsync(IntelligenceAiWorld world, CancellationToken cancellationToken) =>
        world.Runner().RunAsync(
            new IntelligenceAiCall<RelocationRecommendationDto>(
                Tenant,
                WarehouseKey,
                Member,
                IntelligenceAiKind.Recommendation,
                Question: null,
                ProposalId: null,
                IntelligenceAiPrompts.RecommendationPurpose,
                IntelligenceAiPrompts.Recommendation,
                Brief.InputJson,
                IntelligenceAiSchemas.Recommendation,
                json => IntelligenceAiAnswers.TryParseRecommendation(json, Brief),
                (dto, id) => dto with { AiRequestId = id }),
            cancellationToken);

    [Fact]
    public async Task UnavailableIs422AndWritesNothing()
    {
        var world = new IntelligenceAiWorld { Availability = new(false, "no_provider_key") };

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => RunAsync(world, Ct));

        Assert.Equal("wms.intelligence.ai_unavailable", error.Code);
        Assert.Equal(["describe"], world.Log);
        Assert.Empty(world.Rows);
        Assert.Empty(world.Audits);
    }

    [Fact]
    public async Task OverTheMemberLimitIs429WithRetryAfterSecondsAndWritesNothing()
    {
        var world = new IntelligenceAiWorld { Limits = new(1, 100) };
        world.MemberTimes.Add(world.UtcNow.AddMinutes(-50));

        var error = await Assert.ThrowsAsync<IntelligenceAiRateLimitedException>(() => RunAsync(world, Ct));

        Assert.Equal("wms.intelligence.ai_rate_limited", error.Code);
        Assert.Equal(600, ((IHasProblemExtensions)error).ProblemExtensions["retryAfterSeconds"]);
        Assert.Equal(
            ["describe", "begin", $"lock intelligence-ai-member:{Member:N}", "times since 1.00:00:00", "end"], world.Log);
        Assert.Empty(world.Rows);
        Assert.Empty(world.Audits);
    }

    [Fact]
    public async Task TheRowIsPendingBeforeCallingAndNoTransactionIsOpenDuringTheCall()
    {
        var world = new IntelligenceAiWorld();

        await RunAsync(world, Ct);

        Assert.Equal(IntelligenceAiStatus.Pending, world.StatusWhileAnalyzing);
        Assert.Equal(0, world.TransactionsWhileAnalyzing);
        Assert.Equal(
            [
                "describe", "begin", $"lock intelligence-ai-member:{Member:N}", "times since 1.00:00:00", "add", "save", "end",
                "analyze", "begin", "find-tracked", "audit", "save", "end",
            ],
            world.Log);
        var ask = Assert.Single(world.Asks);
        Assert.Equal(
            new WarehouseAiAsk(
                Tenant, "wms.relocation.recommendation", IntelligenceAiPrompts.Recommendation, Brief.InputJson, null,
                IntelligenceAiSchemas.Recommendation),
            ask);
    }

    [Fact]
    public async Task AnOkAnswerIsCompletedAuditedAndReturnedWithItsRequestId()
    {
        var world = new IntelligenceAiWorld();

        var dto = await RunAsync(world, Ct);

        var row = Assert.Single(world.Rows);
        Assert.Equal(row.Id, dto.AiRequestId);
        Assert.Equal(
            (IntelligenceAiStatus.Ok, IntelligenceAiKind.Recommendation, Member, "anthropic", "claude-curated", (long?)120, (long?)45),
            (row.Status, row.Kind, row.MemberId, row.Provider, row.Model, row.InputTokens, row.OutputTokens));
        Assert.Null(row.ErrorCode);
        Assert.Equal(world.UtcNow, row.CompletedAt);
        using var answer = JsonDocument.Parse(row.Answer!);
        Assert.False(answer.RootElement.TryGetProperty("aiRequestId", out _));
        Assert.Equal("LessTravel", answer.RootElement.GetProperty("params").GetProperty("objective").GetString());
        Assert.Equal("Acerca lo que más rota.", answer.RootElement.GetProperty("explanation")[0].GetString());

        var audit = Assert.Single(world.Audits);
        Assert.Equal(("wms.intelligence.ai_called", "wms.intelligence_ai_request", row.Id.ToString()), (audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal(
            ["errorCode", "inputTokens", "kind", "model", "outputTokens", "proposalId", "provider", "status", "warehouseId"],
            audit.Fields.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("Recommendation", "Ok", WarehouseKey.ToString()), (audit.Fields["kind"], audit.Fields["status"], audit.Fields["warehouseId"]));
    }

    [Theory]
    [InlineData("""{"objective":"Faster","scope":"All","maxMoves":5,"rules":{"comfortLevelsOnly":true,"sameAisleOnly":false},"explanation":["secreto del modelo"],"evidence":[]}""")]
    [InlineData(null)]
    public async Task AnInvalidAnswerIsLoggedWithoutTheModelOutputAndIs502(string? json)
    {
        // Con json, el parser de Wms la rechaza; sin él, ya la rechazó el puerto.
        var world = new IntelligenceAiWorld { Result = json is null ? Failed(WarehouseAiOutcome.InvalidAnswer) : Ok(json) };

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => RunAsync(world, Ct));

        Assert.Equal("wms.intelligence.ai_invalid_answer", error.Code);
        var row = Assert.Single(world.Rows);
        Assert.Equal((IntelligenceAiStatus.InvalidAnswer, "wms.intelligence.ai_invalid_answer"), (row.Status, row.ErrorCode));
        Assert.Null(row.Answer);
        var audit = Assert.Single(world.Audits);
        Assert.Equal("InvalidAnswer", audit.Fields["status"]);
        Assert.DoesNotContain(audit.Fields.Values, value => value?.Contains("secreto", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData(17, 17)]
    [InlineData(null, 30)]
    public async Task AProviderRateLimitIs429AndLogged(int? providerSeconds, int expected)
    {
        var world = new IntelligenceAiWorld
        {
            Result = Failed(
                WarehouseAiOutcome.RateLimited,
                retryAfter: providerSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null),
        };

        var error = await Assert.ThrowsAsync<IntelligenceAiRateLimitedException>(() => RunAsync(world, Ct));

        Assert.Equal(expected, ((IHasProblemExtensions)error).ProblemExtensions["retryAfterSeconds"]);
        var row = Assert.Single(world.Rows);
        Assert.Equal((IntelligenceAiStatus.RateLimited, "wms.intelligence.ai_rate_limited"), (row.Status, row.ErrorCode));
        Assert.Single(world.Audits);
    }

    [Fact]
    public async Task AProviderFailureIs502ProviderFailedAndLogged()
    {
        var world = new IntelligenceAiWorld { Result = Failed(WarehouseAiOutcome.ProviderFailed, "ai.provider.unavailable") };

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => RunAsync(world, Ct));

        Assert.Equal("wms.intelligence.ai_provider_failed", error.Code);
        var row = Assert.Single(world.Rows);
        Assert.Equal((IntelligenceAiStatus.ProviderFailed, "ai.provider.unavailable"), (row.Status, row.ErrorCode));
        Assert.Single(world.Audits);
    }

    [Fact]
    public async Task AKeyRejectedDuringTheCallIs422AndLogged()
    {
        var world = new IntelligenceAiWorld { Result = Failed(WarehouseAiOutcome.Unavailable, "no_provider_key") };

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => RunAsync(world, Ct));

        Assert.Equal("wms.intelligence.ai_unavailable", error.Code);
        var row = Assert.Single(world.Rows);
        Assert.Equal((IntelligenceAiStatus.Unavailable, "no_provider_key"), (row.Status, row.ErrorCode));
        Assert.Single(world.Audits);
    }

    [Fact]
    public async Task TheCompletionIsSavedEvenIfTheCallerCancelled()
    {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var world = new IntelligenceAiWorld { DuringAnalyze = caller.Cancel };

        await RunAsync(world, caller.Token);

        Assert.Equal(IntelligenceAiStatus.Ok, Assert.Single(world.Rows).Status);
        Assert.Single(world.Audits);
    }
}
