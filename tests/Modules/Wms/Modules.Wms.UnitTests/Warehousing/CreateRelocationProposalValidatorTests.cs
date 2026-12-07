using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §4.1: el cuerpo de <c>POST …/relocation-proposals</c>.</summary>
public sealed class CreateRelocationProposalValidatorTests
{
    private static CreateRelocationProposalCommand Command(
        string? objective = "LessTravel", string? scope = "All", int? maxMoves = 10, RelocationRulesRequest? rules = null) =>
        CreateRelocationProposalCommand.From(
            Guid.NewGuid(), Guid.NewGuid(), new CreateRelocationProposalRequest(objective, scope, maxMoves, rules));

    private static IReadOnlyList<(string Field, string Message)> Errors(CreateRelocationProposalCommand command) =>
        [.. new CreateRelocationProposalValidator().Validate(command).Errors.Select(error => (error.PropertyName, error.ErrorMessage))];

    [Theory]
    [InlineData("LessTravel", "ClassA", 1)]
    [InlineData("Ergonomics", "ClassAB", 200)]
    [InlineData("Balance", "All", 50)]
    public void AValidBodyPasses(string objective, string scope, int maxMoves) =>
        Assert.Empty(Errors(Command(objective, scope, maxMoves)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("lesstravel")]
    [InlineData("1")]
    public void UnknownObjectiveOrScopeIsAFieldError(string? value)
    {
        Assert.Equal(
            [("Objective", "Elige un objetivo: LessTravel, Ergonomics o Balance.")],
            Errors(Command(objective: value)));
        Assert.Equal(
            [("Scope", "Elige un alcance: ClassA, ClassAB o All.")],
            Errors(Command(scope: value)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(201)]
    public void MaxMovesOutsideOneToTwoHundredIsAFieldError(int? maxMoves) =>
        Assert.Equal([("MaxMoves", "El máximo de movimientos va de 1 a 200.")], Errors(Command(maxMoves: maxMoves)));

    private static CreateRelocationProposalCommand Confirmed(string? origin, Guid? aiRequestId) =>
        CreateRelocationProposalCommand.From(
            Guid.NewGuid(), Guid.NewGuid(),
            new CreateRelocationProposalRequest("LessTravel", "All", 10, null, origin, aiRequestId));

    // Spec 2026-12-07 (reubicación asistida por IA) §4.2.
    [Theory]
    [InlineData("rules")]
    [InlineData("Manual")]
    [InlineData("")]
    [InlineData("1")]
    public void OriginIsRulesOrAiAssisted(string origin) =>
        Assert.Equal([("Origin", "El origen es Rules o AiAssisted.")], Errors(Confirmed(origin, null)));

    [Fact]
    public void AiAssistedNeedsAnAiRequestId()
    {
        Assert.Empty(Errors(Confirmed("AiAssisted", Guid.NewGuid())));
        foreach (var missing in new Guid?[] { null, Guid.Empty })
        {
            Assert.Equal(
                [("AiRequestId", "Con AiAssisted, manda el aiRequestId de la recomendación.")],
                Errors(Confirmed("AiAssisted", missing)));
        }
    }

    [Theory]
    [InlineData("Rules")]
    [InlineData(null)]
    public void RulesForbidsAnAiRequestId(string? origin) =>
        Assert.Equal(
            [("AiRequestId", "Sólo una propuesta AiAssisted lleva aiRequestId.")],
            Errors(Confirmed(origin, Guid.NewGuid())));

    [Fact]
    public void AMissingOriginMeansRules()
    {
        var command = Command();

        Assert.Null(command.AiRequestId);
        Assert.Empty(Errors(command));
        Assert.Empty(Errors(Confirmed("Rules", null)));
    }

    [Fact]
    public void MissingRulesMeansBothOff()
    {
        var without = Command(rules: null);
        var empty = Command(rules: new RelocationRulesRequest(null, null));
        var on = Command(rules: new RelocationRulesRequest(true, true));

        Assert.False(without.ComfortLevelsOnly);
        Assert.False(without.SameAisleOnly);
        Assert.False(empty.ComfortLevelsOnly);
        Assert.False(empty.SameAisleOnly);
        Assert.True(on.ComfortLevelsOnly);
        Assert.True(on.SameAisleOnly);
    }
}
