using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 784), paso 7: la forma del cuerpo de <c>POST …/schedule/suggest</c>.</summary>
public sealed class SuggestProjectScheduleValidatorTests
{
    private static readonly SuggestProjectScheduleValidator Validator = new();
    private static readonly DateOnly Start = new(2026, 12, 24);

    [Fact]
    public void TheStartDateIsRequired()
    {
        var result = Validator.Validate(new SuggestProjectScheduleRequest(null, 8));

        var error = Assert.Single(result.Errors);
        Assert.Equal("StartsOn", error.PropertyName);
        Assert.Equal("Elige la fecha de inicio.", error.ErrorMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(-1)]
    public void HoursPerDayOutsideTheDayAreMarked(int hoursPerDay)
    {
        var result = Validator.Validate(new SuggestProjectScheduleRequest(Start, hoursPerDay));

        var error = Assert.Single(result.Errors);
        Assert.Equal("HoursPerDay", error.PropertyName);
        Assert.Equal("Las horas por día van de 1 a 24.", error.ErrorMessage);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(24)]
    [InlineData(null)]
    public void HoursPerDayFromOneToTwentyFourOrAbsentAreValid(int? hoursPerDay) =>
        Assert.True(Validator.Validate(new SuggestProjectScheduleRequest(Start, hoursPerDay)).IsValid);
}
