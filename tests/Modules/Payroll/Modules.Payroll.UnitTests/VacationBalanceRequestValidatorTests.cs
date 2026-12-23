using Modules.Payroll.Application;

namespace Modules.Payroll.UnitTests;

/// <summary>La forma del cuerpo del saldo de vacaciones: las claves de <c>errors</c> son las del contrato HTTP.</summary>
public sealed class VacationBalanceRequestValidatorTests
{
    private static readonly Guid Company = Guid.CreateVersion7();
    private static readonly DateOnly AsOf = new(2026, 6, 13);

    private static string[] Failed(VacationBalanceRequest request) =>
        new VacationBalanceRequestValidator().Validate(request).Errors
            .Select(failure => failure.PropertyName).Distinct().Order().ToArray();

    private static VacationBalanceRequest Valid(string days = "10") =>
        new(Company, decimal.Parse(days, System.Globalization.CultureInfo.InvariantCulture), AsOf);

    [Theory]
    [InlineData("0")]
    [InlineData("10.25")]
    [InlineData("360")]
    public void AValidBodyPasses(string days) => Assert.Empty(Failed(Valid(days)));

    [Fact]
    public void WithoutCompanyFailsOnCompanyId() =>
        Assert.Equal(["CompanyId"], Failed(Valid() with { CompanyId = null }));

    [Fact]
    public void WithoutCompanyTheMessageAsksForTheEmpresa()
    {
        var result = new VacationBalanceRequestValidator().Validate(Valid() with { CompanyId = null });

        Assert.Equal("Elige la empresa.", Assert.Single(result.Errors).ErrorMessage);
    }

    [Fact]
    public void WithoutInitialDaysFailsOnInitialDays() =>
        Assert.Equal(["InitialDays"], Failed(Valid() with { InitialDays = null }));

    [Theory]
    [InlineData("-1")]
    [InlineData("360.01")]
    [InlineData("1.234")]
    public void InitialDaysOutOfRangeOrWithThreeDecimalsFail(string days) =>
        Assert.Equal(["InitialDays"], Failed(Valid(days)));

    [Fact]
    public void WithoutAsOfDateFailsOnAsOfDate() =>
        Assert.Equal(["AsOfDate"], Failed(Valid() with { AsOfDate = null }));
}
