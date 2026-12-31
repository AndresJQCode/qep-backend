using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class RoundDraftRequestTests
{
    private static readonly DateTimeOffset Now = PosFixtures.Now;

    private static RoundDraftRequest Start() =>
        RoundDraftRequest.Start(Guid.CreateVersion7(), PosFixtures.TenantId, Guid.CreateVersion7(), PosFixtures.Cashier, Now);

    private static void Complete(RoundDraftRequest request, RoundDraftRequestStatus status, string? errorCode = null) =>
        request.Complete(status, errorCode, new RoundDraftUsage("anthropic", "claude-test", 1200, 80), Now.AddSeconds(3));

    [Fact]
    public void ARequestIsCompletedOnce()
    {
        var request = Start();
        Assert.Equal((RoundDraftRequestStatus.Pending, Now, (DateTimeOffset?)null), (request.Status, request.CreatedAt, request.CompletedAt));
        Assert.Throws<InvalidOperationException>(() => Complete(request, RoundDraftRequestStatus.Pending));

        Complete(request, RoundDraftRequestStatus.Ok);

        Assert.Equal(RoundDraftRequestStatus.Ok, request.Status);
        Assert.Equal((null, "anthropic", "claude-test"), (request.ErrorCode, request.Provider, request.Model));
        Assert.Equal((1200L, 80L), (request.InputTokens, request.OutputTokens));
        Assert.Equal(Now.AddSeconds(3), request.CompletedAt);
        Assert.Throws<InvalidOperationException>(() => Complete(request, RoundDraftRequestStatus.ProviderFailed, "timeout"));
    }

    [Fact]
    public void AnOkRequestHasNoErrorCode() =>
        Assert.Throws<ArgumentException>(() => Complete(Start(), RoundDraftRequestStatus.Ok, "timeout"));
}
