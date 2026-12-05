using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-05 (país de la bodega) §3.3: los carriles por país en el alta y en la edición, con el error en el campo que el
/// formulario marca. Las mismas filas corren sobre los dos validadores: comparten <c>WarehouseLocalityRules</c> por <c>Include</c>.</summary>
public sealed class WarehouseLocalityValidatorTests
{
    private static readonly Guid SomeId = Guid.CreateVersion7();

    public static TheoryData<string, string?, string?, string?, string> Invalid => new()
    {
        // país, cityId, cityName, regionId, campo con el error
        { "C", null, null, null, "Country" },
        { "COL", null, null, null, "Country" },
        { "C1", null, null, null, "Country" },
        { "ÑA", null, null, null, "Country" },
        { "CO", null, "Bogotá", null, "CityName" },
        { "CO", null, null, "some", "RegionId" },
        { "CO", null, null, "empty", "RegionId" },
        { "co", null, "Bogotá", null, "CityName" },
        { "ES", "some", null, null, "CityId" },
        { "ES", null, new string('a', 121), null, "CityName" },
        { "ES", null, null, "empty", "RegionId" },
    };

    public static TheoryData<string, string?, string?, string?> Valid => new()
    {
        { "CO", null, null, null },
        { "CO", "some", null, null },
        { "ES", null, null, null },
        { "es", null, "  Madrid  ", "some" },
        { "ES", null, "   " + new string('a', 120) + "   ", null },
        { "ES", null, "   ", null },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void EachLaneRejectsTheFieldThatDoesNotBelong(string country, string? cityId, string? cityName, string? regionId, string field)
    {
        var (create, update) = Validate(country, cityId, cityName, regionId);

        Assert.Equal([field], create.Errors.Select(error => error.PropertyName).Distinct());
        Assert.Equal([field], update.Errors.Select(error => error.PropertyName).Distinct());
    }

    [Theory]
    [MemberData(nameof(Valid))]
    public void EachLaneAcceptsItsOwnFields(string country, string? cityId, string? cityName, string? regionId)
    {
        var (create, update) = Validate(country, cityId, cityName, regionId);

        Assert.True(create.IsValid, string.Join(", ", create.Errors));
        Assert.True(update.IsValid, string.Join(", ", update.Errors));
    }

    private static (FluentValidation.Results.ValidationResult Create, FluentValidation.Results.ValidationResult Update) Validate(
        string country, string? cityId, string? cityName, string? regionId)
    {
        var city = Id(cityId);
        var region = Id(regionId);
        var create = new CreateWarehouseValidator().Validate(
            new CreateWarehouseCommand(Guid.NewGuid(), "BOG", "Bodega", city, country, cityName, region));
        var update = new UpdateWarehouseValidator().Validate(
            new UpdateWarehouseCommand(Guid.NewGuid(), Guid.NewGuid(), "Bodega", city, true, 1, country, cityName, region));
        return (create, update);
    }

    private static Guid? Id(string? value) => value switch
    {
        null => null,
        "empty" => Guid.Empty,
        _ => SomeId,
    };
}
