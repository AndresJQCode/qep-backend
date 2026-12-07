using System.Reflection;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §3.4: la propuesta, sus estados y sus invariantes.</summary>
public sealed class RelocationProposalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static RelocationMove Move(int ordinal, string? rejection = null, params RelocationMoveLine[] lines) =>
        RelocationMove.Create(
            ordinal,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "A",
            pickLines: 3,
            lines.Length == 0 ? [new RelocationMoveLine(null, 5m)] : lines,
            rejection,
            savedMetersPerDay: 1.5m);

    private static RelocationProposal Draft(int maxMoves = 10, params RelocationMove[] moves) =>
        DraftWith(null, maxMoves, moves);

    private static RelocationProposal DraftWith(RelocationAiOrigin? ai, int maxMoves = 10, params RelocationMove[] moves) =>
        RelocationProposal.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            RelocationObjective.LessTravel,
            RelocationScope.All,
            maxMoves,
            new RelocationRules(false, true),
            profileVersion: 3,
            layoutVersion: 7,
            Now.AddDays(-90),
            Now,
            windowDays: 12,
            "Packing",
            new RelocationMetrics(10m, 1m, 50m),
            new RelocationMetrics(8m, 0.8m, 100m),
            moves,
            Guid.NewGuid(),
            Now,
            ai);

    [Fact]
    public void AnAiAssistedDraftKeepsItsExplanationAndRequest()
    {
        var requestId = Guid.NewGuid();

        var proposal = DraftWith(new RelocationAiOrigin(requestId, ["Primero.", "Segundo."]), moves: [Move(1)]);

        Assert.Equal(RelocationOrigin.AiAssisted, proposal.Origin);
        Assert.Equal(requestId, proposal.AiRequestId);
        Assert.Equal(["Primero.", "Segundo."], proposal.AiExplanation);
        Assert.Throws<ArgumentException>(() => DraftWith(new RelocationAiOrigin(requestId, [])));
        Assert.Throws<ArgumentException>(() => DraftWith(new RelocationAiOrigin(requestId, ["a", " "])));
        Assert.Throws<ArgumentException>(() => DraftWith(new RelocationAiOrigin(requestId, [.. Enumerable.Repeat("a", 7)])));
        Assert.Throws<ArgumentException>(() => DraftWith(new RelocationAiOrigin(Guid.Empty, ["a"])));
    }

    [Fact]
    public void ARulesDraftHasNoAiExplanation()
    {
        var proposal = Draft(moves: [Move(1)]);

        Assert.Equal(RelocationOrigin.Rules, proposal.Origin);
        Assert.Null(proposal.AiExplanation);
        Assert.Null(proposal.AiRequestId);
    }

    [Fact]
    public void ADraftExpiresTwentyFourHoursAfterItWasCreated()
    {
        var proposal = Draft(moves: [Move(1), Move(2, RelocationErrorCodes.Rejection.DestinationFull)]);

        Assert.Equal(TimeSpan.FromHours(24), RelocationProposal.Lifetime);
        Assert.Equal(RelocationProposalStatus.Draft, proposal.Status);
        Assert.Equal(RelocationOrigin.Rules, proposal.Origin);
        Assert.Equal(Now.AddHours(24), proposal.ExpiresAt);
        Assert.Equal(1, proposal.ValidCount);
        Assert.Equal(1, proposal.Version);
        Assert.False(proposal.IsExpired(Now.AddHours(24).AddTicks(-1)));
        Assert.True(proposal.IsExpired(Now.AddHours(24)));
    }

    [Fact]
    public void AMoveSumsItsLinesAndKeepsThemInLotOrderWithoutLotFirst()
    {
        var low = new Guid("00000000-0000-0000-0000-000000000001");
        var high = new Guid("00000000-0000-0000-0000-000000000002");

        var move = Move(1, null, new RelocationMoveLine(high, 1m), new RelocationMoveLine(null, 2m), new RelocationMoveLine(low, 4m));

        Assert.Equal(7m, move.Units);
        Assert.Equal([null, low, high], move.Lines.Select(line => line.LotId));
        Assert.True(move.Valid);
        Assert.Null(move.HandlingUnitId);
        Assert.Null(move.TaskId);
    }

    [Fact]
    public void ADraftRejectsBrokenInvariants()
    {
        Assert.Throws<ArgumentException>(() => Draft(maxMoves: 0));
        Assert.Throws<ArgumentException>(() => Draft(maxMoves: 201));
        Assert.Throws<ArgumentException>(() => Draft(moves: [Move(2)]));
        Assert.Throws<ArgumentException>(() => Draft(moves: [Move(1), Move(1)]));
        Assert.Throws<ArgumentException>(() => Draft(maxMoves: 1, moves: [Move(1), Move(2)]));
    }

    [Fact]
    public void ApprovingSetsWhoWhenAndOneTaskPerValidMove()
    {
        var proposal = Draft(moves: [Move(1), Move(2, RelocationErrorCodes.Rejection.DestinationBlocked), Move(3)]);
        var by = Guid.NewGuid();
        var first = Guid.NewGuid();
        var third = Guid.NewGuid();

        proposal.Approve(by, Now.AddHours(1), new Dictionary<int, Guid> { [1] = first, [3] = third });

        Assert.Equal(RelocationProposalStatus.Approved, proposal.Status);
        Assert.Equal(by, proposal.ResolvedBy);
        Assert.Equal(Now.AddHours(1), proposal.ResolvedAt);
        Assert.Equal(2, proposal.Version);
        Assert.Equal([first, null, third], proposal.Moves.Select(move => move.TaskId));
    }

    [Fact]
    public void ApprovingWithMissingOrExtraTaskIdsThrows()
    {
        var proposal = Draft(moves: [Move(1), Move(2, RelocationErrorCodes.Rejection.DestinationFull)]);

        Assert.Throws<ArgumentException>(() => proposal.Approve(Guid.NewGuid(), Now, new Dictionary<int, Guid>()));
        Assert.Throws<ArgumentException>(() => proposal.Approve(
            Guid.NewGuid(), Now, new Dictionary<int, Guid> { [1] = Guid.NewGuid(), [2] = Guid.NewGuid() }));
        Assert.Throws<ArgumentException>(() => proposal.Approve(
            Guid.NewGuid(), Now, new Dictionary<int, Guid> { [2] = Guid.NewGuid() }));
        Assert.Equal(RelocationProposalStatus.Draft, proposal.Status);
        Assert.All(proposal.Moves, move => Assert.Null(move.TaskId));
    }

    [Fact]
    public void OnlyADraftCanBeApprovedOrMarkedStale()
    {
        var stale = Draft(moves: [Move(1)]);
        stale.MarkStale(Now.AddHours(2));

        Assert.Equal(RelocationProposalStatus.Stale, stale.Status);
        Assert.Equal(Now.AddHours(2), stale.ResolvedAt);
        Assert.Null(stale.ResolvedBy);
        Assert.Equal(2, stale.Version);
        Assert.Throws<InvalidOperationException>(() => stale.MarkStale(Now));
        Assert.Throws<InvalidOperationException>(() => stale.Approve(
            Guid.NewGuid(), Now, new Dictionary<int, Guid> { [1] = Guid.NewGuid() }));
    }

    [Fact]
    public void DraftAndStaleCanBeDiscardedButResolvedOnesCannot()
    {
        var by = Guid.NewGuid();
        var draft = Draft(moves: [Move(1)]);
        var stale = Draft(moves: [Move(1)]);
        stale.MarkStale(Now);
        var approved = Draft(moves: [Move(1)]);
        approved.Approve(by, Now, new Dictionary<int, Guid> { [1] = Guid.NewGuid() });

        draft.Discard(by, Now.AddHours(1));
        stale.Discard(by, Now.AddHours(1));

        Assert.All([draft, stale], proposal =>
        {
            Assert.Equal(RelocationProposalStatus.Discarded, proposal.Status);
            Assert.Equal(by, proposal.ResolvedBy);
            Assert.Equal(Now.AddHours(1), proposal.ResolvedAt);
        });
        Assert.Equal(2, draft.Version);
        Assert.Equal(3, stale.Version);
        Assert.Throws<InvalidOperationException>(() => draft.Discard(by, Now));
        Assert.Throws<InvalidOperationException>(() => approved.Discard(by, Now));
    }

    [Fact]
    public void EffectiveStatusIsStaleWhenExpiredOrLayoutOrProfileChanged()
    {
        var proposal = Draft(moves: [Move(1)]);

        Assert.Equal(RelocationProposalStatus.Draft, proposal.EffectiveStatus(Now, 7, 3));
        Assert.Equal(RelocationProposalStatus.Stale, proposal.EffectiveStatus(Now.AddHours(24), 7, 3));
        Assert.Equal(RelocationProposalStatus.Stale, proposal.EffectiveStatus(Now, 8, 3));
        Assert.Equal(RelocationProposalStatus.Stale, proposal.EffectiveStatus(Now, 7, 4));
        Assert.Equal(RelocationProposalStatus.Stale, proposal.EffectiveStatus(Now, 7, null));
        Assert.Equal(RelocationProposalStatus.Draft, proposal.Status);

        proposal.Discard(Guid.NewGuid(), Now);

        Assert.Equal(RelocationProposalStatus.Discarded, proposal.EffectiveStatus(Now.AddHours(48), 8, null));
    }

    [Fact]
    public void TheProposalHasNoSetterForItsMoves()
    {
        const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

        foreach (var type in new[] { typeof(RelocationProposal), typeof(RelocationMove) })
        {
            Assert.DoesNotContain(type.GetProperties(PublicInstance), property => property.SetMethod?.IsPublic == true);
        }

        var moves = typeof(RelocationProposal).GetProperty(nameof(RelocationProposal.Moves))!;
        Assert.Equal(typeof(IReadOnlyList<RelocationMove>), moves.PropertyType);
    }

    [Fact]
    public void TheErrorCodesAreTheOnesOfTheContract()
    {
        Assert.Equal("wms.relocation.no_layout", RelocationErrorCodes.NoLayout);
        Assert.Equal("wms.relocation.no_active_profile", RelocationErrorCodes.NoActiveProfile);
        Assert.Equal("wms.relocation.proposal_not_found", RelocationErrorCodes.ProposalNotFound);
        Assert.Equal("wms.relocation.proposal_stale", RelocationErrorCodes.ProposalStale);
        Assert.Equal("wms.relocation.already_resolved", RelocationErrorCodes.AlreadyResolved);
        Assert.Equal("handling_unit_has_open_task", RelocationErrorCodes.Rejection.HandlingUnitHasOpenTask);
        Assert.Equal("destination_blocked", RelocationErrorCodes.Rejection.DestinationBlocked);
        Assert.Equal("storage_class_mismatch", RelocationErrorCodes.Rejection.StorageClassMismatch);
        Assert.Equal("destination_full", RelocationErrorCodes.Rejection.DestinationFull);
    }
}
