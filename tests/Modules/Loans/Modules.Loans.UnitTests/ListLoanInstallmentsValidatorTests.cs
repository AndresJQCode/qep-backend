using Modules.Loans.Application;

namespace Modules.Loans.UnitTests;

public sealed class ListLoanInstallmentsValidatorTests
{
    private static List<string> Errors(int page) =>
        new ListLoanInstallmentsValidator()
            .Validate(new ListLoanInstallmentsQuery(Guid.CreateVersion7(), null, page, 100))
            .Errors.Select(error => error.PropertyName).ToList();

    [Fact]
    public void APageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(Errors(21474836));
        Assert.Equal(["Page"], Errors(21474837));
    }
}
