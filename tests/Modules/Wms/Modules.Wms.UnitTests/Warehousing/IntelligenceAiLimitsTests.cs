using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §7.4: el tope por miembro, con las ventanas móviles del copiloto.</summary>
public sealed class IntelligenceAiLimitsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static readonly IntelligenceAiLimits Limits = new(3, 5);

    private static IReadOnlyList<DateTimeOffset> Ago(params int[] minutes) => [.. minutes.Select(minute => Now.AddMinutes(-minute))];

    [Fact]
    public void UnderBothLimitsThereIsNoWait()
    {
        Assert.Null(Limits.RetryAfter(Ago(), Now));
        Assert.Null(Limits.RetryAfter(Ago(1, 2, 90, 100), Now));
        // Una consulta de hace exactamente una hora ya no cuenta en la ventana de la hora.
        Assert.Null(Limits.RetryAfter(Ago(1, 2, 60), Now));
    }

    [Fact]
    public void TheHourWindowWaitsForTheOldestToLeave()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), Limits.RetryAfter(Ago(5, 50, 20), Now));
    }

    [Fact]
    public void TheDayWindowWins()
    {
        // Las dos ventanas llenas: manda la espera más larga.
        Assert.Equal(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(500), Limits.RetryAfter(Ago(1, 2, 3, 400, 500), Now));
    }

    [Fact]
    public void TheRateLimitCarriesRetryAfterSeconds()
    {
        var limited = new IntelligenceAiRateLimitedException(TimeSpan.FromSeconds(90.2));

        Assert.Equal("wms.intelligence.ai_rate_limited", limited.Code);
        Assert.Equal("Hiciste muchas consultas a la IA seguidas. Intenta de nuevo más tarde.", limited.Message);
        Assert.Equal(TimeSpan.FromSeconds(90.2), limited.RetryAfter);
        Assert.Equal(91, limited.ProblemExtensions["retryAfterSeconds"]);
        Assert.Equal(1, new IntelligenceAiRateLimitedException(TimeSpan.Zero).ProblemExtensions["retryAfterSeconds"]);
    }
}
