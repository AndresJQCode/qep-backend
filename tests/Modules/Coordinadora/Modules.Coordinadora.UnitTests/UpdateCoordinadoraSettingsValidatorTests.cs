using Modules.Coordinadora.Application.Settings;
using Modules.Coordinadora.Domain;

namespace Modules.Coordinadora.UnitTests;

/// <summary>El validador da el campo del 422 (<c>validation.failed</c> con <c>errors</c>); el dominio da el código. Estas pruebas miran la regla
/// de la combinación entre el tipo de empaque (<c>ubl</c>) y el código de producto.</summary>
public sealed class UpdateCoordinadoraSettingsValidatorTests
{
    private static readonly UpdateCoordinadoraSettingsValidator Validator = new();

    private static UpdateCoordinadoraSettingsCommand Command(int packagingType, string? productCode, int? serviceLevel = 1) => new(
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        "Bodega Ritual",
        "Calle 43 3-23",
        "3170044722",
        Guid.CreateVersion7(),
        "2",
        productCode,
        serviceLevel,
        null,
        new CoordinadoraPackageInput(10, 20, 30, 1.5m, 1),
        packagingType,
        0m,
        false,
        null,
        0);

    private static List<string> FailedProperties(int packagingType, string? productCode, int? serviceLevel = 1) =>
        Validator.Validate(Command(packagingType, productCode, serviceLevel)).Errors.Select(error => error.PropertyName).ToList();

    [Theory]
    [InlineData("58")]
    [InlineData("00")]
    public void AnAutomaticPackagingWithAProductCodeOtherThanZeroFailsOnProductCode(string productCode) =>
        Assert.Equal(["ProductCode"], FailedProperties(CoordinadoraSettings.PackagingAutomatic, productCode));

    [Theory]
    [InlineData("0")]
    [InlineData(" 0 ")]
    [InlineData(null)]
    [InlineData("")]
    public void AnAutomaticPackagingWithZeroOrNoProductCodePasses(string? productCode) =>
        Assert.Empty(FailedProperties(CoordinadoraSettings.PackagingAutomatic, productCode));

    [Fact]
    public void GoodsPackagingDoesNotRestrictTheProductCode() =>
        Assert.Empty(FailedProperties(CoordinadoraSettings.PackagingGoods, "58"));

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(100)]
    public void AServiceLevelOutsideTheClosedListFailsOnServiceLevel(int level) =>
        Assert.Equal(["ServiceLevel"], FailedProperties(CoordinadoraSettings.PackagingGoods, "58", level));

    [Fact]
    public void TheServiceLevelMessageIsTheSameOneTheDomainRaises() =>
        Assert.Equal(
            CoordinadoraSettings.ServiceLevelNotAllowedMessage,
            Validator.Validate(Command(CoordinadoraSettings.PackagingGoods, "58", 2)).Errors.Single().ErrorMessage);

    [Theory]
    [InlineData(1)]
    [InlineData(22)]
    [InlineData(26)]
    [InlineData(null)]
    public void AServiceLevelOfTheClosedListOrNullPasses(int? level) =>
        Assert.Empty(FailedProperties(CoordinadoraSettings.PackagingGoods, "58", level));

    [Fact]
    public void AnUnknownPackagingTypeReportsOnlyPackagingType() =>
        Assert.Equal(["PackagingType"], FailedProperties(2, "58"));
}
