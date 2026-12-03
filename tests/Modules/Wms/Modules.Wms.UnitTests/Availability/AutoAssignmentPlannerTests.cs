using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §5.2 y §5.3 (R4): el plan de una pasada del motor, sin base.</summary>
public sealed class AutoAssignmentPlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Y = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Z = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static AssignmentTaskCandidate Task(int n, int priority = 0, bool urgent = false, WarehouseTaskType type = WarehouseTaskType.Putaway) =>
        new(Guid.Parse($"00000000-0000-0000-0000-{n:D12}"), type, priority, urgent, Now.AddMinutes(-1), null);

    private static AssignmentOperatorCandidate Operator(Guid member, int load = 0, int idleMinutes = 0) =>
        new(member, load, Now.AddMinutes(-idleMinutes));

    private static IReadOnlyList<AssignmentOffer> Plan(
        AssignmentTaskCandidate[] tasks,
        AssignmentOperatorCandidate[] operators,
        Func<Guid, WarehouseTaskType, bool>? canDo = null,
        Func<Guid, Guid, bool>? excluded = null) =>
        AutoAssignmentPlanner.Plan(tasks, operators, canDo ?? ((_, _) => true), excluded ?? ((_, _) => false), Now);

    [Fact]
    public void ReadyTaskGoesToTheLeastLoadedThenTheLongestIdle()
    {
        var offers = Plan([Task(1)], [Operator(X, load: 1, idleMinutes: 30), Operator(Y, idleMinutes: 5), Operator(Z, idleMinutes: 20)]);

        Assert.Equal([new AssignmentOffer(Task(1).TaskId, Z)], offers);
    }

    [Fact]
    public void TheBestTaskIsOfferedFirstAndEachOperatorGetsOneOffer()
    {
        var offers = Plan([Task(1), Task(2, urgent: true), Task(3)], [Operator(X, idleMinutes: 10), Operator(Y, idleMinutes: 5)]);

        Assert.Equal([new AssignmentOffer(Task(2).TaskId, X), new AssignmentOffer(Task(1).TaskId, Y)], offers);
    }

    [Fact]
    public void AnOperatorWhoCannotDoTheTypeIsSkipped()
    {
        var offers = Plan(
            [Task(1, type: WarehouseTaskType.Count)],
            [Operator(X, idleMinutes: 10), Operator(Y)],
            canDo: (member, type) => member == Y || type != WarehouseTaskType.Count);

        Assert.Equal([new AssignmentOffer(Task(1).TaskId, Y)], offers);
    }

    [Fact]
    public void AnExcludedPairIsSkippedButTheOperatorStaysForTheNextTask()
    {
        var offers = Plan(
            [Task(1, priority: 5), Task(2)],
            [Operator(X)],
            excluded: (task, member) => task == Task(1).TaskId && member == X);

        Assert.Equal([new AssignmentOffer(Task(2).TaskId, X)], offers);
    }

    [Fact]
    public void WithoutOperatorsThereIsNoPlan() => Assert.Empty(Plan([Task(1)], []));

    // Revisión I-1: una tarea que quedó sin oferta sólo por un enfriamiento vuelve a mirarse cuando termina; sin esto el despertador se
    // borraba y la tarea Automatic se quedaba libre para siempre (next da 204 en Automatic).
    private static DateTimeOffset? RetryAt(
        AssignmentTaskCandidate[] tasks,
        AssignmentOperatorCandidate[] operators,
        IReadOnlyList<AssignmentOffer> offers,
        Dictionary<(Guid TaskId, Guid MemberId), DateTimeOffset?> exclusions,
        Func<Guid, WarehouseTaskType, bool>? canDo = null) =>
        AutoAssignmentPlanner.RetryAt(tasks, operators, offers, canDo ?? ((_, _) => true), exclusions);

    [Fact]
    public void TheEndOfACooldownIsWhenToLookAgain()
    {
        var retry = RetryAt(
            [Task(1), Task(2)],
            [Operator(X), Operator(Y)],
            [],
            new() { [(Task(1).TaskId, X)] = Now.AddMinutes(12), [(Task(2).TaskId, Y)] = Now.AddMinutes(4) });

        Assert.Equal(Now.AddMinutes(4), retry);
    }

    [Fact]
    public void APermanentExclusionOrAnOfferedTaskGivesNoRetry()
    {
        // El Count de su propia novedad no se le ofrece nunca; una tarea ya ofrecida no espera a nadie.
        var permanent = RetryAt([Task(1)], [Operator(X)], [], new() { [(Task(1).TaskId, X)] = null });
        var offered = RetryAt(
            [Task(1)], [Operator(X), Operator(Y)], [new AssignmentOffer(Task(1).TaskId, Y)], new() { [(Task(1).TaskId, X)] = Now.AddMinutes(3) });

        Assert.Null(permanent);
        Assert.Null(offered);
    }

    [Fact]
    public void ACooldownOfSomeoneWhoCannotDoTheTypeGivesNoRetry() =>
        Assert.Null(RetryAt(
            [Task(1, type: WarehouseTaskType.Count)], [Operator(X)], [], new() { [(Task(1).TaskId, X)] = Now.AddMinutes(3) },
            canDo: (_, type) => type != WarehouseTaskType.Count));
}
