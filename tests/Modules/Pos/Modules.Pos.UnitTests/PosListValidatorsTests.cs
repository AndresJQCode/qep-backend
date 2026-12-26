using FluentValidation.Results;
using Modules.Pos.Application;

namespace Modules.Pos.UnitTests;

/// <summary>El tope de <c>page</c> de las tres listas del POS: el salto <c>(page - 1) * pageSize</c> tiene que caber en un <c>int</c>.</summary>
public sealed class PosListValidatorsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static List<string> Errors(ValidationResult result) => result.Errors.Select(error => error.PropertyName).ToList();

    private static List<string> SessionErrors(int page) =>
        Errors(new ListCashSessionsValidator().Validate(new ListCashSessionsQuery(Tenant, null, null, null, page, 100)));

    private static List<string> SaleErrors(int page) =>
        Errors(new ListPosSalesValidator().Validate(new ListPosSalesQuery(Tenant, null, null, null, null, null, null, page, 100)));

    private static List<string> ProductErrors(int page) =>
        Errors(new SearchPosProductsValidator().Validate(new SearchPosProductsQuery(Tenant, null, page, 60)));

    [Fact]
    public void ACashSessionPageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(SessionErrors(21474836));
        Assert.Equal(["Page"], SessionErrors(21474837));
    }

    [Fact]
    public void ASalePageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(SaleErrors(21474836));
        Assert.Equal(["Page"], SaleErrors(21474837));
    }

    [Fact]
    public void AProductPageWhoseOffsetDoesNotFitIsRejected()
    {
        Assert.Empty(ProductErrors(35791394));
        Assert.Equal(["Page"], ProductErrors(35791395));
    }
}
