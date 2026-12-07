using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>
/// Spec 2026-12-07 §6 B1: los filtros de texto de <c>/layout/bins</c> son listas (clave repetida) y un valor desconocido es 422 con la
/// clave del campo en singular (<c>Role</c>, <c>DisplayState</c>), no <c>DisplayState[1]</c>.
/// </summary>
public sealed class ListLayoutBinsValidatorTests
{
    private static ListLayoutBinsQuery Query(
        IReadOnlyList<string>? roles = null,
        IReadOnlyList<string>? displayStates = null,
        int? level = null,
        string? occupancyBand = null,
        IReadOnlyList<Guid>? variantIds = null) =>
        new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), [], [], [], roles ?? [], displayStates ?? [], variantIds ?? [], false, false, level,
            occupancyBand);

    [Fact]
    public void AHundredVariantsAreValidAndOneMoreIsAnErrorOnVariantId()
    {
        static IReadOnlyList<Guid> Ids(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7())];

        var atTheLimit = new ListLayoutBinsValidator().Validate(Query(variantIds: Ids(100)));
        var over = new ListLayoutBinsValidator().Validate(Query(variantIds: Ids(101)));

        Assert.True(atTheLimit.IsValid);
        Assert.Equal("VariantId", Assert.Single(over.Errors).PropertyName);
    }

    [Fact]
    public void NoFiltersIsValid() => Assert.True(new ListLayoutBinsValidator().Validate(Query()).IsValid);

    [Fact]
    public void KnownValuesOfEveryFilterAreValid()
    {
        var result = new ListLayoutBinsValidator().Validate(
            Query(["Storage", "Picking"], ["Blocked", "Reserved"], 2, "Mid"));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ASingleUnknownValueAmongValidOnesFailsWithTheFieldKey()
    {
        var states = new ListLayoutBinsValidator().Validate(Query(displayStates: ["Blocked", "Nope"]));
        var roles = new ListLayoutBinsValidator().Validate(Query(roles: ["Storage", "Nope"]));

        Assert.Equal("DisplayState", Assert.Single(states.Errors).PropertyName);
        Assert.Equal("Role", Assert.Single(roles.Errors).PropertyName);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("blocked")]
    public void NumbersAndOtherCasingAreNotStates(string value)
    {
        var result = new ListLayoutBinsValidator().Validate(Query(displayStates: [value]));

        Assert.Equal("DisplayState", Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void AnEmptyValueIsIgnoredAsItWasWhenTheFilterWasASingleText()
    {
        var result = new ListLayoutBinsValidator().Validate(Query(roles: [""], displayStates: [""]));

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void LevelMustBePositive(int level)
    {
        var result = new ListLayoutBinsValidator().Validate(Query(level: level));

        Assert.Equal("Level", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData("low")]
    [InlineData("Full")]
    [InlineData("1")]
    public void TheOccupancyBandMustBeAKnownName(string band)
    {
        var result = new ListLayoutBinsValidator().Validate(Query(occupancyBand: band));

        Assert.Equal("OccupancyBand", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData("Low")]
    [InlineData("Mid")]
    [InlineData("High")]
    public void TheThreeBandsAreValid(string band) =>
        Assert.True(new ListLayoutBinsValidator().Validate(Query(occupancyBand: band)).IsValid);
}
