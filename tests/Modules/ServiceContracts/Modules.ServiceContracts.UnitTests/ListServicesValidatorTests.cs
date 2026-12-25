using Modules.ServiceContracts.Application;

namespace Modules.ServiceContracts.UnitTests;

public sealed class ListServicesValidatorTests
{
    private static List<string> Errors(int page) =>
        new ListServicesValidator()
            .Validate(new ListServicesQuery(Guid.CreateVersion7(), null, "active", null, page, 100))
            .Errors.Select(error => error.PropertyName).ToList();

    [Fact]
    public void APageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(Errors(21474836));
        Assert.Equal(["Page"], Errors(21474837));
    }
}
