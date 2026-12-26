using Modules.Loans.Application;

namespace Modules.Loans.UnitTests;

public sealed class ListLoansValidatorTests
{
    private static List<string> Errors(int page) =>
        new ListLoansValidator()
            .Validate(new ListLoansQuery(Guid.CreateVersion7(), "active", null, page, 100))
            .Errors.Select(error => error.PropertyName).ToList();

    [Fact]
    public void APageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(Errors(21474836));
        Assert.Equal(["Page"], Errors(21474837));
    }
}
