using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 784), paso 2: la forma del cuerpo de <c>PUT …/schedule</c>. Si una historia es del proyecto no se decide
/// acá (es del agregado), sólo si el cuerpo trae lo que hace falta y marca la fila que falla.</summary>
public sealed class SaveProjectScheduleValidatorTests
{
    private static readonly SaveProjectScheduleValidator Validator = new();

    private static DateOnly March(int day) => new(2027, 3, day);

    private static ProjectScheduleChangeRequest Row(Guid? storyId = null) => new(storyId ?? Guid.CreateVersion7(), March(1), March(5));

    private static List<ProjectScheduleChangeRequest?> Rows(int count) =>
        Enumerable.Range(0, count).Select(_ => (ProjectScheduleChangeRequest?)Row()).ToList();

    private static FluentValidation.Results.ValidationResult Validate(IReadOnlyList<ProjectScheduleChangeRequest?>? changes) =>
        Validator.Validate(new SaveProjectScheduleRequest(changes));

    public static TheoryData<string, List<ProjectScheduleChangeRequest?>?> BadLists()
    {
        var repeated = Guid.CreateVersion7();
        return new TheoryData<string, List<ProjectScheduleChangeRequest?>?>
        {
            { "Envía al menos un cambio.", null },
            { "Envía al menos un cambio.", [] },
            { "Puedes guardar hasta 500 cambios a la vez.", Rows(501) },
            { "Hay historias repetidas en la lista.", [Row(repeated), Row(repeated)] },
        };
    }

    [Theory]
    [MemberData(nameof(BadLists))]
    public void TheListIsRequiredBoundedAndWithoutRepeats(string message, List<ProjectScheduleChangeRequest?>? changes)
    {
        var error = Assert.Single(Validate(changes).Errors);

        Assert.Equal("Changes", error.PropertyName);
        Assert.Equal(message, error.ErrorMessage);
    }

    [Fact]
    public void FiveHundredDifferentStoriesAreValid() => Assert.True(Validate(Rows(500)).IsValid);

    [Fact]
    public void BeyondTheLimitNoRowIsRead()
    {
        var result = Validate(Enumerable.Repeat<ProjectScheduleChangeRequest?>(null, 501).ToList());

        var error = Assert.Single(result.Errors);
        Assert.Equal("Changes", error.PropertyName);
    }

    [Fact]
    public void EachBadRowIsMarkedOnItsField()
    {
        var result = Validate(
            [
                null,
                new ProjectScheduleChangeRequest(null, March(1), March(5)),
                new ProjectScheduleChangeRequest(Guid.Empty, March(1), March(5)),
                new ProjectScheduleChangeRequest(Guid.CreateVersion7(), March(20), March(19)),
            ]);

        Assert.Equal(
            ["Changes[0]", "Changes[1].StoryId", "Changes[2].StoryId", "Changes[3].StartDate"],
            result.Errors.Select(error => error.PropertyName).Order(StringComparer.Ordinal));
        Assert.Equal(
            "Indica la historia y sus fechas.",
            Assert.Single(result.Errors, error => error.PropertyName == "Changes[0]").ErrorMessage);
        Assert.Equal(
            "La fecha de inicio no puede ser posterior a la fecha objetivo.",
            Assert.Single(result.Errors, error => error.PropertyName == "Changes[3].StartDate").ErrorMessage);
    }

    [Fact]
    public void NullOneSidedAndEqualDatesAreValid()
    {
        var result = Validate(
            [
                new ProjectScheduleChangeRequest(Guid.CreateVersion7(), null, null),
                new ProjectScheduleChangeRequest(Guid.CreateVersion7(), March(1), null),
                new ProjectScheduleChangeRequest(Guid.CreateVersion7(), null, March(5)),
                new ProjectScheduleChangeRequest(Guid.CreateVersion7(), March(5), March(5)),
            ]);

        Assert.True(result.IsValid);
    }
}
