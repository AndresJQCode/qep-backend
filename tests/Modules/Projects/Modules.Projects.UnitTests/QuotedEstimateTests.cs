using System.Globalization;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>De horas cotizadas a minutos (tarjeta 779): la regla que comparten el tablero y la rentabilidad.</summary>
public sealed class QuotedEstimateTests
{
    private static readonly Guid Role = Guid.Parse("01900000-0000-7000-8000-0000000000a1");

    [Theory]
    [InlineData(new string[0], 0)]
    [InlineData(new[] { "8" }, 480)]
    [InlineData(new[] { "1.5" }, 90)]
    [InlineData(new[] { "1.25", "0.5" }, 105)]
    [InlineData(new[] { "0.01" }, 1)]
    [InlineData(new[] { "0.01", "0.01" }, 1)]
    public void HoursBecomeMinutesRoundingTheSumOnce(string[] hours, int minutes)
    {
        var estimates = hours.Select(value => new QuotedEstimate(Role, decimal.Parse(value, CultureInfo.InvariantCulture)));

        Assert.Equal(minutes, QuotedEstimate.MinutesOf(estimates));
    }
}
