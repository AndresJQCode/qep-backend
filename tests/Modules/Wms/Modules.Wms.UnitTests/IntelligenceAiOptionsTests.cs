using Modules.Wms.Infrastructure;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §7.4: el tope por miembro tiene valores por defecto y un tope de cero o
/// negativo no deja arrancar.</summary>
public sealed class IntelligenceAiOptionsTests
{
    [Fact]
    public void TheDefaultsAreTwentyAnHourAndAHundredADay()
    {
        var options = new WmsIntelligenceAiOptions();

        Assert.Equal("Wms:IntelligenceAi", WmsIntelligenceAiOptions.SectionName);
        Assert.Equal((20, 100), (options.RequestsPerHour, options.RequestsPerDay));
        Assert.True(new WmsIntelligenceAiOptionsValidator().Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(20, -1)]
    public void ALimitThatIsNotPositiveIsInvalidAndTheMessageNamesTheSection(int perHour, int perDay)
    {
        var result = new WmsIntelligenceAiOptionsValidator().Validate(
            null, new WmsIntelligenceAiOptions { RequestsPerHour = perHour, RequestsPerDay = perDay });

        Assert.True(result.Failed);
        Assert.Contains("Wms:IntelligenceAi", result.FailureMessage, StringComparison.Ordinal);
    }
}
