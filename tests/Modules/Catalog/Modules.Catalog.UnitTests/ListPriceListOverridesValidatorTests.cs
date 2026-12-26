using Modules.Catalog.Application;

namespace Modules.Catalog.UnitTests;

public sealed class ListPriceListOverridesValidatorTests
{
    private static List<string> Errors(int page) =>
        new ListPriceListOverridesValidator()
            .Validate(new ListPriceListOverridesQuery(Guid.CreateVersion7(), Guid.CreateVersion7(), null, page, 100))
            .Errors.Select(error => error.PropertyName).ToList();

    [Fact]
    public void APageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(Errors(21474836));
        Assert.Equal(["Page"], Errors(21474837));
    }
}
