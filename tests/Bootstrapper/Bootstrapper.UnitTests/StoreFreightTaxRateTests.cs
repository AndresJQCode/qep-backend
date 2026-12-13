using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

public sealed class StoreFreightTaxRateTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid RateId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task WithoutAFreightRateItIsNull()
    {
        var port = new StoreFreightTaxRate(new FakeQuotationSettingsStore(null), new FakeQuotationTaxRates(Rate(isActive: true)));

        Assert.Null(await port.FindActivePercentageAsync(Tenant, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnInactiveRateIsNull()
    {
        var port = new StoreFreightTaxRate(new FakeQuotationSettingsStore(RateId), new FakeQuotationTaxRates(Rate(isActive: false)));

        Assert.Null(await port.FindActivePercentageAsync(Tenant, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnActiveRateGivesItsPercentage()
    {
        var port = new StoreFreightTaxRate(new FakeQuotationSettingsStore(RateId), new FakeQuotationTaxRates(Rate(isActive: true)));

        Assert.Equal(19, await port.FindActivePercentageAsync(Tenant, TestContext.Current.CancellationToken));
    }

    private static QuotationTaxRateRef Rate(bool isActive) => new(RateId, "IVA flete", 19, isActive);

    private sealed class FakeQuotationTaxRates(params QuotationTaxRateRef[] rates) : IQuotationTaxRateLookup
    {
        public Task<QuotationTaxRateRef?> FindAsync(Guid tenantId, Guid taxRateId, CancellationToken cancellationToken) =>
            Task.FromResult(rates.FirstOrDefault(rate => rate.Id == taxRateId));
    }
}
