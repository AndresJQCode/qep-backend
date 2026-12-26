using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 786), paso 4: la forma del cuerpo de <c>PUT …/dependencies</c>. Si una historia es del proyecto o cierra un
/// ciclo lo decide el agregado.</summary>
public sealed class SetStoryDependenciesValidatorTests
{
    private static readonly SetStoryDependenciesValidator Validator = new();

    private static List<Guid?> Ids(int count) =>
        Enumerable.Range(0, count).Select(_ => (Guid?)Guid.CreateVersion7()).ToList();

    private static FluentValidation.Results.ValidationResult Validate(IReadOnlyList<Guid?>? ids) =>
        Validator.Validate(new SetStoryDependenciesRequest(ids));

    public static TheoryData<string, List<Guid?>?> BadLists()
    {
        var repeated = Guid.CreateVersion7();
        return new TheoryData<string, List<Guid?>?>
        {
            { "Envía la lista de dependencias, aunque esté vacía.", null },
            { "Una historia puede depender de hasta 20 historias.", Ids(21) },
            { "Hay historias repetidas en la lista.", [repeated, repeated] },
        };
    }

    [Theory]
    [MemberData(nameof(BadLists))]
    public void TheListIsRequiredBoundedAndWithoutRepeats(string message, List<Guid?>? ids)
    {
        var error = Assert.Single(Validate(ids).Errors);

        Assert.Equal("DependsOnStoryIds", error.PropertyName);
        Assert.Equal(message, error.ErrorMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void AnEmptyListAndTwentyDifferentStoriesAreValid(int count) => Assert.True(Validate(Ids(count)).IsValid);

    public static TheoryData<Guid?> BadElements() => new() { (Guid?)null, Guid.Empty };

    [Theory]
    [MemberData(nameof(BadElements))]
    public void AMissingStoryIsMarkedOnItsIndex(Guid? element)
    {
        var error = Assert.Single(Validate([element]).Errors);

        Assert.Equal("DependsOnStoryIds[0]", error.PropertyName);
        Assert.Equal("Indica la historia.", error.ErrorMessage);
    }

    [Fact]
    public void BeyondTheLimitNoElementIsRead()
    {
        var error = Assert.Single(Validate(Enumerable.Repeat<Guid?>(null, 21).ToList()).Errors);

        Assert.Equal("DependsOnStoryIds", error.PropertyName);
    }
}
