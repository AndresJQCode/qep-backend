using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

/// <summary>D-2 (owner, 2026-12-02): una pantalla que no conoce las marcas no puede borrarlas en silencio.</summary>
public sealed class SavedIncomeMarksTests
{
    private static readonly Guid Employee = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Other = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Concept = Guid.Parse("00000000-0000-0000-0002-000000000004");
    private static readonly PayrollActor Ana = new(Guid.Parse("01900000-0000-7000-8000-0000000000a1"), "Ana Gómez");
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);

    private static readonly IncomeInputRequest Old = new(Concept, 1_000m, false);

    private static IReadOnlyList<PeriodInput> Saved(bool occasional, bool alreadyPaid)
    {
        var period = PayrollPeriod.Open(
            PayrollPeriodId.New(), Guid.NewGuid(), Guid.NewGuid(),
            (new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 15), PayrollHalf.First), Ana, Now);
        period.ReplaceInputs(
            Employee, [new PeriodInputDraft(Concept, ConceptKind.Income, null, 1_000m, false, occasional, alreadyPaid)], Ana, Now);
        return period.Inputs;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ABodyWithoutTheNewFieldsWouldLoseEitherMark(bool occasional, bool alreadyPaid) =>
        Assert.True(SavedIncomeMarks.WouldBeLost(Saved(occasional, alreadyPaid), Employee, [Old, Old]));

    [Fact]
    public void WithoutSavedMarksNothingIsLost() =>
        Assert.False(SavedIncomeMarks.WouldBeLost(Saved(false, false), Employee, [Old]));

    [Fact]
    public void TheMarksOfAnotherEmployeeDoNotCount() =>
        Assert.False(SavedIncomeMarks.WouldBeLost(Saved(true, true), Other, [Old]));

    [Fact]
    public void AnEmptyListIsAnExplicitDeletion() =>
        Assert.False(SavedIncomeMarks.WouldBeLost(Saved(true, true), Employee, []));

    [Fact]
    public void OneLineWithANewFieldIsEnoughToKnowTheScreenIsNew()
    {
        Assert.False(SavedIncomeMarks.WouldBeLost(Saved(true, true), Employee, [Old, Old with { Occasional = false }]));
        Assert.False(SavedIncomeMarks.WouldBeLost(Saved(true, true), Employee, [Old with { AlreadyPaid = false }, Old]));
    }
}
