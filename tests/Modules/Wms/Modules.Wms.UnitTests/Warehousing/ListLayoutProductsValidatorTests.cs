using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (<c>layout/products</c>): una búsqueda larga es 422 con la clave <c>Search</c>, como en <c>/wms/variants</c>.</summary>
public sealed class ListLayoutProductsValidatorTests
{
    private static ListLayoutProductsQuery Query(string? search) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), search, 1, 50);

    [Fact]
    public void ASearchOfAHundredCharactersIsValidAndOneMoreIsAnErrorOnSearch()
    {
        var atTheLimit = new ListLayoutProductsValidator().Validate(Query(new string('a', 100)));
        var over = new ListLayoutProductsValidator().Validate(Query(new string('a', 101)));

        Assert.True(atTheLimit.IsValid);
        Assert.Equal("Search", Assert.Single(over.Errors).PropertyName);
    }

    [Fact]
    public void NoSearchIsValid() => Assert.True(new ListLayoutProductsValidator().Validate(Query(null)).IsValid);
}
