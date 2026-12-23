using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>La forma del cuerpo de <c>PUT …/billing/settings</c> (spec 2026-12-23, tarjeta 650). Qué empresa y qué cuenta valen lo decide el
/// handler.</summary>
public sealed class UpdateProjectBillingSettingsValidatorTests
{
    private static readonly UpdateProjectBillingSettingsValidator Validator = new();

    [Theory]
    [InlineData(0)]
    [InlineData(29)]
    public void ACutDayOutsideOneToTwentyEightIsMarked(int cutDay)
    {
        var result = Validator.Validate(new UpdateProjectBillingSettingsRequest(cutDay, null, null));

        Assert.Equal("CutDay", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(28)]
    public void ACutDayInRangeOrNoneIsValid(int? cutDay) =>
        Assert.True(Validator.Validate(new UpdateProjectBillingSettingsRequest(cutDay, null, null)).IsValid);

    [Fact]
    public void ABankWithoutNumberIsMarked()
    {
        var result = Validator.Validate(new UpdateProjectBillingSettingsRequest(
            null, Guid.CreateVersion7(), new ProjectBillingAccountRequest("Bancolombia", null, "COP")));

        Assert.Equal("BillingAccount.AccountNumber", Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void AnAccountWithoutBankOrCurrencyIsMarkedInBoth()
    {
        var result = Validator.Validate(new UpdateProjectBillingSettingsRequest(
            null, Guid.CreateVersion7(), new ProjectBillingAccountRequest("  ", "123", "PESOS")));

        Assert.Equal(
            ["BillingAccount.BankName", "BillingAccount.Currency"], result.Errors.Select(error => error.PropertyName).Order());
    }
}
