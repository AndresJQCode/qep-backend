using System.Text.Json;
using Modules.Hr.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.UnitTests;

public sealed class PositionChoicesTests
{
    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void AnAbsentFieldKeepsWhatIsStored()
    {
        Assert.True(PositionChoices.ReportsTo(default).Keeps);
        Assert.True(PositionChoices.ExamFrequency(default).Keeps);
    }

    [Fact]
    public void ANullClearsIt()
    {
        var boss = PositionChoices.ReportsTo(Json("null"));
        var frequency = PositionChoices.ExamFrequency(Json("null"));

        Assert.False(boss.Keeps);
        Assert.Null(boss.Value);
        Assert.False(frequency.Keeps);
        Assert.Null(frequency.Value);
    }

    [Fact]
    public void AValueIsRead()
    {
        var boss = PositionChoices.ReportsTo(Json("\"01900000-0000-7000-8000-0000000000a1\""));
        var frequency = PositionChoices.ExamFrequency(Json("12"));

        Assert.False(boss.Keeps);
        Assert.Equal(new Guid("01900000-0000-7000-8000-0000000000a1"), boss.Value);
        Assert.False(frequency.Keeps);
        Assert.Equal(12, frequency.Value);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("\"abc\"")]
    [InlineData("{}")]
    [InlineData("\"\\ud800\"")]
    public void ABossThatIsNotAnIdIsInvalid(string json)
    {
        var exception = Assert.Throws<HrDomainException>(() => PositionChoices.ReportsTo(Json(json)));

        Assert.Equal("hr.position.reports_to_invalid", exception.Code);
        Assert.Equal("reportsToId", Assert.Single(exception.FieldErrors).Key);
    }

    [Theory]
    [InlineData("\"12\"")]
    [InlineData("1.5")]
    [InlineData("0")]
    [InlineData("37")]
    public void AFrequencyThatIsNotBetween1And36IsInvalid(string json)
    {
        var exception = Assert.Throws<HrDomainException>(() => PositionChoices.ExamFrequency(Json(json)));

        Assert.Equal("hr.settings.exam_frequency_invalid", exception.Code);
        var field = Assert.Single(exception.FieldErrors);
        Assert.Equal("examFrequencyMonths", field.Key);
        Assert.Equal(["La periodicidad va de 1 a 36 meses."], field.Value);
    }
}
