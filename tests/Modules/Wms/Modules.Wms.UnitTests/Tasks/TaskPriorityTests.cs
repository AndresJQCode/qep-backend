using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Tasks;

public sealed class TaskPriorityTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 5)]
    [InlineData(19, 5)]
    [InlineData(20, 6)]
    [InlineData(59, 7)]
    [InlineData(70, 8)]
    [InlineData(200, 15)]
    [InlineData(1000, 55)]
    public void AgingHasNoCap(int minutesInThePool, int score) =>
        Assert.Equal(score, TaskPriority.Score(5, false, Now.AddMinutes(-minutesInThePool), null, Now));

    /// <summary>D-5: lo viejo termina por pasar a todo lo nuevo; un Move (3) iguala a un pick nuevo (7) a los 80 min.</summary>
    [Fact]
    public void AnOldMoveEqualsAFreshPickAfterEightyMinutes()
    {
        const int freshPick = 7;
        Assert.True(TaskPriority.Score(3, false, Now.AddMinutes(-79), null, Now) < freshPick);
        Assert.Equal(freshPick, TaskPriority.Score(3, false, Now.AddMinutes(-80), null, Now));
    }

    /// <summary>Un Count (3) iguala a un Replenish nuevo (8) a los 100 min y lo pasa desde el tramo siguiente.</summary>
    [Fact]
    public void AnOldCountOutranksAFreshReplenishAfterOneHundredMinutes()
    {
        const int freshReplenish = 8;
        Assert.Equal(freshReplenish, TaskPriority.Score(3, false, Now.AddMinutes(-100), null, Now));
        Assert.True(TaskPriority.Score(3, false, Now.AddMinutes(-120), null, Now) > freshReplenish);
    }

    /// <summary>La bandera urgente (+10) sigue por encima de la espera hasta que ésta la alcanza (280 min contra un pick urgente).</summary>
    [Fact]
    public void UrgentStillOutranksAging()
    {
        var urgentPick = TaskPriority.Score(7, true, Now, null, Now);
        Assert.True(urgentPick > TaskPriority.Score(3, false, Now.AddMinutes(-279), null, Now));
        Assert.Equal(urgentPick, TaskPriority.Score(3, false, Now.AddMinutes(-280), null, Now));
    }

    /// <summary>Dos réplicas con relojes corridos: una tarea «liberada en el futuro» no pierde puntos.</summary>
    [Fact]
    public void AgingNeverSubtracts() =>
        Assert.Equal(5, TaskPriority.Score(5, false, Now.AddMinutes(1), null, Now));

    [Fact]
    public void ATaskOutOfThePoolDoesNotAge() =>
        Assert.Equal(5, TaskPriority.Score(5, false, null, null, Now));

    [Fact]
    public void UrgentAddsTen() =>
        Assert.Equal(15, TaskPriority.Score(5, true, Now, null, Now));

    [Fact]
    public void TheScoreAddsEveryTerm() =>
        Assert.Equal(5 + 10 + 4 + 4, TaskPriority.Score(5, true, Now.AddMinutes(-90), Now.AddMinutes(-1), Now));

    [Fact]
    public void ATaskWithoutDueDateHasNoDueTier() => Assert.Equal(0, TaskPriority.DueTier(null, Now));

    [Theory]
    [InlineData(180, 0)]
    [InlineData(121, 0)]
    [InlineData(120, 1)]
    [InlineData(61, 1)]
    [InlineData(60, 2)]
    [InlineData(45, 2)]
    [InlineData(30, 3)]
    [InlineData(20, 3)]
    [InlineData(1, 3)]
    [InlineData(0, 4)]
    [InlineData(-5, 4)]
    public void TheDueTierGrowsAsTheDeadlineApproaches(int minutesLeft, int tier) =>
        Assert.Equal(tier, TaskPriority.DueTier(Now.AddMinutes(minutesLeft), Now));
}
