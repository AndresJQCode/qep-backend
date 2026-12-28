using Modules.Quotations.Infrastructure.Messaging;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 903 §3.1: el payload de <c>catalog.pricing.changed.v1</c>, leído por nombre sin referenciar Catalog.</summary>
public sealed class CatalogEventPayloadsTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid VariantId = Guid.Parse("01900000-0000-7000-8000-000000000002");

    [Fact]
    public void ReadsTheVariants()
    {
        var read = CatalogEventPayloads.TryReadPricingChanged(
            $$"""{"tenantId":"{{TenantId}}","variantIds":["{{VariantId}}"]}""", out var changed);

        Assert.True(read);
        Assert.Equal(TenantId, changed!.TenantId);
        Assert.Equal([VariantId], changed.VariantIds);
    }

    [Fact]
    public void ANullListMeansEveryLineOfTheTenant()
    {
        var read = CatalogEventPayloads.TryReadPricingChanged(
            $$"""{"tenantId":"{{TenantId}}","variantIds":null}""", out var changed);

        Assert.True(read);
        Assert.Null(changed!.VariantIds);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"tenantId":"01900000-0000-7000-8000-000000000001"}""")]
    [InlineData("""{"tenantId":"x","variantIds":null}""")]
    [InlineData("""{"tenantId":"01900000-0000-7000-8000-000000000001","variantIds":"x"}""")]
    [InlineData("""{"tenantId":"01900000-0000-7000-8000-000000000001","variantIds":[1]}""")]
    public void AMalformedPayloadIsRejected(string json)
    {
        Assert.False(CatalogEventPayloads.TryReadPricingChanged(json, out var changed));
        Assert.Null(changed);
    }
}
