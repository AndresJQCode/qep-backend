using System.Globalization;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 631), paso 3: el próximo corte de un proyecto por lo ejecutado es el último día del mes en curso. Los
/// esperados son literales.</summary>
public sealed class BillingCutTests
{
    [Theory]
    [InlineData("2026-12-22", "2026-12-31")]
    [InlineData("2027-02-10", "2027-02-28")]
    [InlineData("2028-02-01", "2028-02-29")]
    [InlineData("2027-01-31", "2027-01-31")]
    public void TheNextCutIsTheLastDayOfTheCurrentMonth(string today, string expected) =>
        Assert.Equal(
            DateOnly.Parse(expected, CultureInfo.InvariantCulture),
            BillingCut.NextOn(DateOnly.Parse(today, CultureInfo.InvariantCulture)));
}
