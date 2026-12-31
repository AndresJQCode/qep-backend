using Modules.Pos.Infrastructure;

namespace Modules.Pos.UnitTests;

/// <summary>Spec 980: los topes del borrador con IA tienen valores por defecto, y uno fuera de rango no deja arrancar.</summary>
public sealed class RoundDraftOptionsTests
{
    [Fact]
    public void TheDefaultsAreAHundredAndTwentyAnHourSixHundredADayAndThreeHundredProducts()
    {
        var options = new PosRoundDraftOptions();

        Assert.Equal("Pos:RoundDraft", PosRoundDraftOptions.SectionName);
        Assert.Equal((120, 600, 300), (options.RequestsPerHour, options.RequestsPerDay, options.MaxMenuProducts));
        Assert.True(new PosRoundDraftOptionsValidator().Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(120, 600, 1000)]
    public void TheLimitsOfTheRangeAreValid(int perHour, int perDay, int menu) =>
        Assert.True(Validate(perHour, perDay, menu).Succeeded);

    [Theory]
    [InlineData(0, 600, 300)]
    [InlineData(-1, 600, 300)]
    [InlineData(120, 0, 300)]
    [InlineData(120, -1, 300)]
    [InlineData(120, 600, 0)]
    [InlineData(120, 600, -1)]
    [InlineData(120, 600, 1001)]
    public void AValueOutOfRangeIsInvalidAndTheMessageNamesTheSection(int perHour, int perDay, int menu)
    {
        var result = Validate(perHour, perDay, menu);

        Assert.True(result.Failed);
        Assert.Contains("Pos:RoundDraft", result.FailureMessage, StringComparison.Ordinal);
    }

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(int perHour, int perDay, int menu) =>
        new PosRoundDraftOptionsValidator().Validate(
            null,
            new PosRoundDraftOptions { RequestsPerHour = perHour, RequestsPerDay = perDay, MaxMenuProducts = menu });
}
