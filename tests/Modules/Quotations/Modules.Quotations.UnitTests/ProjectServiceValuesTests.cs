using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Lo cotizado por fase y tipo de servicio, sin sumar, que la factura de un hito usa para repartir sus bases (spec 2026-12-23,
/// tarjeta 676). Los montos son los del prototipo de <see cref="ProjectPricingFixtures"/>, escritos como literales.</summary>
public sealed class ProjectServiceValuesTests
{
    private readonly ProjectPricingFixtures _fixtures = new();

    [Fact]
    public void EachEntryKeepsItsPhaseItsTypeAndTheRateOfTheDocument()
    {
        var quotation = _fixtures.PricedQuotation(support: new ProjectSupport(30, 1_000_000m, _fixtures.ImplantationType));

        var values = quotation.ProjectServiceValues();

        Assert.NotNull(values);
        var implantation = (_fixtures.ImplantationType, "Implantación", _fixtures.ImplantationVariant);
        var development = (_fixtures.DevelopmentType, "Desarrollo", _fixtures.DevelopmentVariant);
        Assert.Equal(
            [
                (_fixtures.Discovery, false, false, implantation, 19, 4_000_000m),
                (_fixtures.Discovery, false, false, development, 0, 8_000_000m),
                (_fixtures.Build, false, false, development, 0, 31_000_000m),
                (_fixtures.Testing, false, false, development, 0, 16_000_000m),
                (_fixtures.GoLive, false, false, implantation, 19, 3_000_000m),
                (_fixtures.GoLive, false, false, development, 0, 6_000_000m),
                // La opcional también sale, aceptada o no: su hito puede agregarse después.
                (_fixtures.Mobile, true, false, development, 0, 9_500_000m),
                ((Guid?)null, false, true, implantation, 19, 1_000_000m),
            ],
            values.Select(value => (
                value.PhaseId, value.InOptionalPhase, value.IsSupport, (value.ServiceTypeId, value.Name, value.VariantId),
                value.TaxPercentage, value.Value)));
        Assert.All(values, value => Assert.True(value.IsService));
    }

    [Fact]
    public void AQuotationThatItemizesNoVatHasRateZero()
    {
        var quotation = _fixtures.PricedQuotation();
        var lead = new MemberId(Guid.CreateVersion7());
        var account = new QuotationBillingAccount
        {
            CompanyId = Guid.CreateVersion7(),
            BankName = null,
            AccountNumber = null,
            Currency = "COP",
            ChargesVat = false,
        };
        quotation.ApplyProjectPricing(
            _fixtures.Edit(), account, new DateOnly(2027, 1, 20), MunicipalContext.None, _fixtures.ServiceTypes, lead,
            new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));

        var values = quotation.ProjectServiceValues();

        Assert.NotNull(values);
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.Equal(0, value.TaxPercentage));
    }

    [Fact]
    public void AQuotationWithoutAPriceHasNone()
    {
        Assert.Null(_fixtures.UnpricedQuotation().ProjectServiceValues());
    }
}
