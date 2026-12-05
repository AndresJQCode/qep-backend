using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

public sealed class CreateWarehouseValidatorTests
{
    private static readonly CreateWarehouseCommand Valid = new(Guid.NewGuid(), "BOG", "Bogotá", null, "CO", null, null);

    private static FluentValidation.Results.ValidationResult Validate(CreateWarehouseCommand command) =>
        new CreateWarehouseValidator().Validate(command);

    [Fact]
    public void AValidCommandPasses() => Assert.True(Validate(Valid).IsValid);

    // Spec 2026-12-05 (país de la bodega), regla 1: la SPA vieja y Android no mandan el país, y eso se lee como Colombia.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AnAbsentCountryReadsAsColombia(string? country)
    {
        var create = CreateWarehouseCommand.From(Guid.NewGuid(), new CreateWarehouseRequest("BOG", "Bogotá", null, country));
        var update = UpdateWarehouseCommand.From(
            Guid.NewGuid(), Guid.NewGuid(), new UpdateWarehouseRequest("Bogotá", null, true, 1, country));

        Assert.Equal("CO", create.Country);
        Assert.Equal("CO", update.Country);
        Assert.True(Validate(create).IsValid);
    }

    [Fact]
    public void AGivenCountryIsTrimmedAndTheRestPassesRaw()
    {
        var regionId = Guid.CreateVersion7();

        var command = CreateWarehouseCommand.From(
            Guid.NewGuid(), new CreateWarehouseRequest("MAD", "Madrid", null, " es ", "  Madrid ", regionId));

        Assert.Equal(("es", "  Madrid ", regionId), (command.Country, command.CityName, command.RegionId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyCodeIsInvalid(string code)
    {
        var result = Validate(Valid with { Code = code });

        Assert.Contains(result.Errors, error => error.PropertyName == "Code");
    }

    [Fact]
    public void ACodeLongerThan32IsInvalid()
    {
        var result = Validate(Valid with { Code = new string('A', 33) });

        Assert.Contains(result.Errors, error => error.PropertyName == "Code");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AnEmptyNameIsInvalid(string name)
    {
        var result = Validate(Valid with { Name = name });

        Assert.Contains(result.Errors, error => error.PropertyName == "Name");
    }

    [Fact]
    public void ANameLongerThan120IsInvalidInsteadOfReachingTheDomainGuard()
    {
        var result = Validate(Valid with { Name = new string('x', 121) });

        Assert.Contains(result.Errors, error => error.PropertyName == "Name");
    }
}
