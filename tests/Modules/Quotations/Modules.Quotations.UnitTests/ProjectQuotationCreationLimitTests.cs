using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>El tope de altas y copias de cotizaciones de proyecto por miembro (spec 814).</summary>
public sealed class ProjectQuotationCreationLimitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    // Del más nuevo al más viejo: la última entrada es la de hace 45 minutos.
    private static DateTimeOffset[] Creations(int count) =>
        [.. Enumerable.Range(0, count).Select(index => Now.AddMinutes(index == count - 1 ? -45 : -index))];

    [Fact]
    public void TheThirtiethFitsAndTheNextWaitsForTheOldestToLeave()
    {
        Assert.Null(ProjectQuotationCreationLimit.RetryAfter(Creations(29), Now));
        Assert.Equal(TimeSpan.FromMinutes(15), ProjectQuotationCreationLimit.RetryAfter(Creations(30), Now));
    }

    [Fact]
    public void The429CarriesItsCodeAndTheSecondsToWait()
    {
        var error = new ProjectQuotationCreationLimitException(TimeSpan.FromSeconds(90.2));

        Assert.Equal("quotation.project.creation_limit_reached", error.Code);
        Assert.Equal(91, error.ProblemExtensions["retryAfterSeconds"]);
    }
}
