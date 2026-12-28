using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.TestWithholdings;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Spec 901 §3.2 y §3.3: un borrador sigue los datos tributarios vigentes de su cliente (excedente de IVA, tasas y agencia
/// municipal), sin mover líneas ni la facturación propia.
/// </summary>
public sealed class QuotationCustomerTaxSyncTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(2);
    private static readonly DateOnly ValidUntil = new(2026, 12, 31);

    private static readonly Guid Bogota = Guid.Parse("01900000-0000-7000-8000-0000000b0901");

    private static readonly WithholdingRate ReteIcaBogota = Rate("ReteICA Bogotá", "ReteICA", 0.966m, Bogota);
    private static readonly WithholdingRate Retefuente = RetefuenteCo;
    private static readonly WithholdingRate ReteIva = Rate("ReteIVA 15 %", "ReteIVA", 15m);

    private static readonly QuotationBillingAccount AccountBogota = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
        CityId = Bogota,
    };

    private static readonly QuotationPartyDetails OwnBillingParty = new()
    {
        Name = "Sede administrativa",
        IdentificationNumber = "1020304050",
        IdentificationType = PartyIdentificationType.Nit,
        Phone = "3105550134",
        Email = "compras@sede.co",
        Address = "Calle 10 # 45-12",
        DepartmentId = Guid.CreateVersion7(),
        CityId = Guid.CreateVersion7(),
    };

    private static MunicipalContext Context(bool agent) =>
        new(Bogota, [new MunicipalOffer("ReteICA", ReteIcaBogota, agent)]);

    private static Quotation NewQuotation(
        IReadOnlyList<WithholdingRate>? customerWithholdings = null,
        MunicipalContext? municipal = null,
        bool vatSurplus = false)
    {
        var quotation = Quotation.Create(
            QuotationId.New(),
            TenantId,
            "COT-2026-0001",
            Guid.CreateVersion7(),
            AdvisorId,
            ValidUntil,
            paymentMethod: null,
            notes: null,
            QuotationParties.Empty,
            AccountBogota,
            "COP",
            vatSurplus,
            customerWithholdings ?? [Retefuente],
            municipal ?? Context(agent: false),
            AdvisorId,
            Now);

        // 119.000 con el IVA del 19 % adentro: base sin IVA 100.000.
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        return quotation;
    }

    private static Quotation AgentQuotation() => NewQuotation(municipal: Context(agent: true));

    private static CustomerTaxSync? Sync(
        Quotation quotation,
        bool vatSurplus = false,
        IReadOnlyList<WithholdingRate>? rates = null,
        MunicipalContext? municipal = null) =>
        quotation.SyncCustomerTaxData(vatSurplus, rates ?? [Retefuente], municipal ?? Context(agent: false), Later);

    [Fact]
    public void TurningTheSurplusOnRemovesTheVatAndBumpsTheVersion()
    {
        var quotation = NewQuotation();
        var version = quotation.Version;
        var updatedBy = quotation.UpdatedBy;

        var sync = Sync(quotation, vatSurplus: true);

        Assert.NotNull(sync);
        Assert.True(sync.VatSurplus);
        Assert.Empty(sync.Added);
        Assert.Empty(sync.Removed);
        Assert.True(quotation.CustomerVatSurplus);
        Assert.Equal(0m, quotation.TaxAmount);
        Assert.Equal(100_000m, quotation.Total);
        Assert.Equal(version + 1, quotation.Version);
        Assert.Equal(Later, quotation.UpdatedAt);
        Assert.Equal(updatedBy, quotation.UpdatedBy);
    }

    [Fact]
    public void TurningTheSurplusOffChargesTheVatAgain()
    {
        var quotation = NewQuotation(vatSurplus: true);

        var sync = Sync(quotation, vatSurplus: false);

        Assert.False(sync!.VatSurplus);
        Assert.Equal(19_000m, quotation.TaxAmount);
        Assert.Equal(119_000m, quotation.Total);
    }

    [Fact]
    public void TheLinesKeepTheirPriceDiscountAndTaxRate()
    {
        var quotation = NewQuotation();
        var before = Assert.Single(quotation.Items);
        var (price, discount, tax) = (before.UnitPrice, before.DiscountPercentage, before.TaxPercentage);

        Sync(quotation, vatSurplus: true, rates: [ReteIva]);

        var after = Assert.Single(quotation.Items);
        Assert.Equal(price, after.UnitPrice);
        Assert.Equal(discount, after.DiscountPercentage);
        Assert.Equal(tax, after.TaxPercentage);
    }

    [Fact]
    public void ANewRateIsAddedAndARemovedOneLeaves()
    {
        var quotation = NewQuotation();

        var sync = Sync(quotation, rates: [ReteIva]);

        Assert.Null(sync!.VatSurplus);
        Assert.Equal([ReteIva], sync.Added);
        Assert.Equal([Retefuente], sync.Removed);
        Assert.Equal([ReteIva], quotation.CustomerWithholdings.Select(row => row.Rate));
        // 15 % sobre la base de 100.000; los 2.500 de la Retefuente ya no están.
        Assert.Equal(15_000m, quotation.RetentionAmount);
    }

    [Fact]
    public void AKeptRateKeepsItsPhotoWhenTheCatalogChanged()
    {
        var quotation = NewQuotation();
        var version = quotation.Version;

        var sync = Sync(quotation, rates: [Retefuente with { Percentage = 3.5m, Name = "Retefuente 3,5 %" }]);

        Assert.Null(sync);
        Assert.Equal([Retefuente], quotation.CustomerWithholdings.Select(row => row.Rate));
        Assert.Equal(version, quotation.Version);
    }

    [Fact]
    public void TheOrderOfTheRatesIsNotAChange()
    {
        var quotation = NewQuotation([Retefuente, ReteIva]);
        var version = quotation.Version;

        var sync = Sync(quotation, rates: [ReteIva, Retefuente]);

        Assert.Null(sync);
        Assert.Equal([Retefuente, ReteIva], quotation.CustomerWithholdings.Select(row => row.Rate));
        Assert.Equal(version, quotation.Version);
    }

    [Fact]
    public void AnEditedMunicipalPercentageSurvivesASurplusChange()
    {
        var quotation = AgentQuotation();
        quotation.SetWithholdingPercentage("ReteICA", 0.8m, AdvisorId, Now);

        var sync = Sync(quotation, vatSurplus: true, municipal: Context(agent: true));

        Assert.Empty(sync!.Added);
        Assert.Empty(sync.Removed);
        var municipal = quotation.CustomerWithholdings.Single(row => row.Type == "ReteICA");
        Assert.Equal(0.8m, municipal.Percentage);
        Assert.True(municipal.Overridden);
    }

    [Fact]
    public void LosingTheAgentCityRemovesTheMunicipalRow()
    {
        var quotation = AgentQuotation();
        quotation.SetWithholdingPercentage("ReteICA", 0.8m, AdvisorId, Now);

        var sync = Sync(quotation, municipal: Context(agent: false));

        var removed = Assert.Single(sync!.Removed);
        Assert.Equal("ReteICA", removed.Type);
        Assert.True(removed.Overridden);
        Assert.Equal(0.8m, removed.Percentage);
        Assert.Equal([Retefuente], quotation.CustomerWithholdings.Select(row => row.Rate));
    }

    [Fact]
    public void BecomingAnAgentAddsTheCompanysRate()
    {
        var quotation = NewQuotation();

        var sync = Sync(quotation, municipal: Context(agent: true));

        Assert.Equal([ReteIcaBogota], sync!.Added);
        Assert.Equal([Retefuente, ReteIcaBogota], quotation.CustomerWithholdings.Select(row => row.Rate));
    }

    [Fact]
    public void OwnBillingKeepsItsTotalsAndItsSelections()
    {
        var quotation = NewQuotation();
        quotation.UpdateDetails(
            ValidUntil, null, null, new QuotationParties(OwnBillingParty, null, BillingVatSurplus: false), AccountBogota, null,
            isRetail: false, globalScaleFloor: null, Context(agent: false), AdvisorId, Now);
        quotation.SetBillingWithholdings([Retefuente], AdvisorId, Now);
        var totals = (quotation.TaxAmount, quotation.Total, quotation.RetentionAmount, quotation.NetTotal);

        var sync = Sync(quotation, vatSurplus: true, rates: [ReteIva]);

        Assert.NotNull(sync);
        Assert.Equal(totals, (quotation.TaxAmount, quotation.Total, quotation.RetentionAmount, quotation.NetTotal));
        Assert.False(quotation.PartyVatSurplus);
        Assert.Equal([Retefuente], quotation.BillingWithholdings.Select(row => row.Rate));

        // De vuelta a los datos del cliente, los vigentes.
        quotation.UpdateDetails(
            ValidUntil, null, null, QuotationParties.Empty, AccountBogota, null, isRetail: false, globalScaleFloor: null,
            Context(agent: false), AdvisorId, Later);

        Assert.Equal(100_000m, quotation.Total);
        Assert.Equal([ReteIva], quotation.CustomerWithholdings.Select(row => row.Rate));
    }

    [Fact]
    public void FinalConsumerKeepsItsTotals()
    {
        var quotation = NewQuotation();
        quotation.UpdateDetails(
            ValidUntil, null, null,
            new QuotationParties(null, null) { BillsToFinalConsumer = true }, AccountBogota, null, isRetail: false,
            globalScaleFloor: null, Context(agent: false), AdvisorId, Now);
        var totals = (quotation.TaxAmount, quotation.Total, quotation.RetentionAmount);

        var sync = Sync(quotation, vatSurplus: true, rates: [ReteIva]);

        Assert.NotNull(sync);
        Assert.True(quotation.CustomerVatSurplus);
        Assert.Equal(totals, (quotation.TaxAmount, quotation.Total, quotation.RetentionAmount));
    }

    [Fact]
    public void NothingChangedReturnsNullAndKeepsTheVersion()
    {
        var quotation = AgentQuotation();
        var version = quotation.Version;
        var updatedAt = quotation.UpdatedAt;

        var sync = Sync(quotation, municipal: Context(agent: true));

        Assert.Null(sync);
        Assert.Equal(version, quotation.Version);
        Assert.Equal(updatedAt, quotation.UpdatedAt);
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("voided")]
    [InlineData("deleted")]
    [InlineData("converted")]
    [InlineData("expired")]
    [InlineData("project")]
    public void ADocumentThatDoesNotFollowTheCustomerIsLeftAlone(string state)
    {
        var quotation = state == "project"
            ? Quotation.CreateProjectPlan(
                QuotationId.New(), TenantId, "QUO-2026-0100", Guid.CreateVersion7(), AdvisorId,
                new ProjectPlanHeader("Proyecto", "Pedido", AdvisorId.Value, null), "COP", false, [], AdvisorId, Now)
            : NewQuotation();
        switch (state)
        {
            case "sent":
                quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
                break;
            case "voided":
                quotation.Void(AdvisorId, Now);
                break;
            case "deleted":
                quotation.Delete(AdvisorId, Now);
                break;
            case "converted":
                quotation.ConvertToOrder(AdvisorId, Now, QuotationProductSnapshot.None);
                break;
            case "expired":
                quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
                quotation.Expire(Now);
                break;
        }

        var version = quotation.Version;

        Assert.False(quotation.FollowsCustomerTaxData);
        Assert.Null(Sync(quotation, vatSurplus: true, rates: [ReteIva]));
        Assert.False(quotation.CustomerVatSurplus);
        Assert.Equal(version, quotation.Version);
    }
}
