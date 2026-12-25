using Modules.ServiceContracts.Application;

namespace Modules.ServiceContracts.UnitTests;

public sealed class ListChargesValidatorTests
{
    private static List<string> Errors(int page) =>
        new ListChargesValidator()
            .Validate(new ListChargesQuery(Guid.CreateVersion7(), "open", false, null, null, page, 100))
            .Errors.Select(error => error.PropertyName).ToList();

    [Fact]
    public void APageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(Errors(21474836));
        Assert.Equal(["Page"], Errors(21474837));
    }
}
