using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Domain;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Tarjeta 637: el día de corte y exigir el anticipo viven en la foto del precio. Valen sólo cuando la cobranza lo permite
/// («por lo ejecutado» para el corte, un hito que se cobra al aprobar para el anticipo) y una aprobada no los cambia.
/// </summary>
public sealed class ProjectBillingTermsTests
{
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions StoredJson =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly ProjectPricingFixtures _prices = new();

    private static IReadOnlyList<ProjectMilestone> WithApproval() =>
        [ProjectPricingFixtures.Percent("Anticipo", 20m)];

    private static IReadOnlyList<ProjectMilestone> ClosingOnly() =>
        [ProjectPricingFixtures.Percent("Al cierre", 100m, ProjectMilestoneTrigger.Closing)];

    private void Price(Quotation quotation, ProjectPricingEdit edit, DateOnly? validUntil = null, QuotationBillingAccount? account = null) =>
        quotation.ApplyProjectPricing(
            edit, account, validUntil ?? new DateOnly(2027, 1, 20), MunicipalContext.None, _prices.ServiceTypes, Lead,
            Now.AddMinutes(10));

    [Fact]
    public void TheCutDayAndTheAdvanceAreStoredWithThePricing()
    {
        var quotation = _prices.UnpricedQuotation();

        Price(quotation, _prices.Edit(WithApproval(), billing: ProjectBillingMode.Executed) with { CutDay = 15, AdvanceRequired = true });

        Assert.Equal(15, quotation.ProjectPricing!.CutDay);
        Assert.True(quotation.ProjectPricing.AdvanceRequired);
    }

    [Theory]
    [InlineData(ProjectBillingMode.Executed, 0)]
    [InlineData(ProjectBillingMode.Executed, 29)]
    [InlineData(ProjectBillingMode.Fixed, 15)]
    public void ACutDayOutsideItsRangeOrInFixedBillingIsRejected(ProjectBillingMode billing, int cutDay)
    {
        var quotation = _prices.UnpricedQuotation();
        var versionBefore = quotation.Version;

        Assert.Throws<ArgumentException>(
            () => Price(quotation, _prices.Edit(WithApproval(), billing: billing) with { CutDay = cutDay }));

        Assert.Equal(versionBefore, quotation.Version);
        Assert.Null(quotation.ProjectPricing);
    }

    [Fact]
    public void AnAdvanceWithoutAnApprovalMilestoneIsRejected()
    {
        var quotation = _prices.UnpricedQuotation();
        var versionBefore = quotation.Version;

        Assert.Throws<ArgumentException>(
            () => Price(quotation, _prices.Edit(ClosingOnly(), billing: ProjectBillingMode.Executed) with { AdvanceRequired = true }));

        Assert.Equal(versionBefore, quotation.Version);
        Assert.Null(quotation.ProjectPricing);
    }

    [Fact]
    public void APricingStoredBeforeTheTermsRequiresNoAdvance()
    {
        var stored = JsonSerializer.Serialize(_prices.Pricing(), StoredJson);
        var before = System.Text.Json.Nodes.JsonNode.Parse(stored)!.AsObject();
        before.Remove("cutDay");
        before.Remove("advanceRequired");

        var pricing = JsonSerializer.Deserialize<ProjectPricing>(before.ToJsonString(), StoredJson);

        Assert.NotNull(pricing);
        Assert.Null(pricing.CutDay);
        Assert.False(pricing.AdvanceRequired);
    }

    [Fact]
    public void PricingsThatDifferOnlyInATermAreNotEqual()
    {
        Assert.NotEqual(ProjectPricing.Initial, ProjectPricing.Initial with { CutDay = 15 });
        Assert.NotEqual(ProjectPricing.Initial, ProjectPricing.Initial with { AdvanceRequired = true });
        Assert.Equal(ProjectPricing.Initial with { CutDay = 15 }, ProjectPricing.Initial with { CutDay = 15 });
    }

    [Fact]
    public void TheHashCodeIncludesTheCutDayAndTheAdvance()
    {
        var pricing = ProjectPricing.Initial;
        var advance = pricing with { AdvanceRequired = true };
        var cut = pricing with { CutDay = 15 };

        Assert.Equal(pricing.GetHashCode(), (pricing with { }).GetHashCode());
        Assert.NotEqual(pricing, advance);
        // El hash esperado, armado a mano con los diez campos que entran en Equals/GetHashCode: determinista, sin depender de una colisión.
        Assert.Equal(Expected(advance), advance.GetHashCode());
        Assert.Equal(Expected(cut), cut.GetHashCode());
        Assert.NotEqual(Expected(pricing), Expected(advance));

        static int Expected(ProjectPricing p)
        {
            var hash = new HashCode();
            hash.Add(p.Mode);
            hash.Add(p.GlobalPrice);
            hash.Add(p.DefaultServiceTypeId);
            hash.Add(p.BillingMode);
            hash.Add(p.Support);
            hash.Add(p.Rates.Count);
            hash.Add(p.Milestones.Count);
            hash.Add(p.CutDay);
            hash.Add(p.AdvanceRequired);
            return hash.ToHashCode();
        }
    }

    [Fact]
    public void ChangingTheClientViewKeepsTheTerms()
    {
        var quotation = _prices.UnpricedQuotation();
        Price(quotation, _prices.Edit(WithApproval(), billing: ProjectBillingMode.Executed) with { CutDay = 15, AdvanceRequired = true });

        quotation.SetProjectClientView(new ProjectClientViewSettings(false, true), Lead, Now.AddMinutes(20));

        Assert.Equal(15, quotation.ProjectPricing!.CutDay);
        Assert.True(quotation.ProjectPricing.AdvanceRequired);
    }

    private Quotation ApprovedWithTerms()
    {
        var quotation = _prices.UnpricedQuotation();
        var account = new QuotationBillingAccount
        {
            CompanyId = Guid.CreateVersion7(),
            BankName = null,
            AccountNumber = null,
            Currency = "COP",
            Country = "CO",
            ChargesVat = true
        };
        Price(quotation, _prices.Edit(WithApproval(), billing: ProjectBillingMode.Executed) with { CutDay = 15, AdvanceRequired = true }, null, account);
        quotation.MarkProjectReady(Lead, Now.AddMinutes(20));
        quotation.ApproveProject(new DateOnly(2026, 12, 15), ProjectApprovalChannel.Phone, new HashSet<Guid>(), Lead, Now.AddHours(1));
        return quotation;
    }

    [Fact]
    public void AnApprovedQuotationKeepsItsTerms()
    {
        var quotation = ApprovedWithTerms();
        var versionBefore = quotation.Version;

        var error = Assert.Throws<QuotationsDomainException>(() => Price(
            quotation, _prices.Edit(WithApproval(), billing: ProjectBillingMode.Executed) with { CutDay = 20, AdvanceRequired = true }));

        Assert.Equal(ProjectErrors.StageInvalid, error.Code);
        Assert.Equal(15, quotation.ProjectPricing!.CutDay);
        Assert.True(quotation.ProjectPricing.AdvanceRequired);
        Assert.Equal(versionBefore, quotation.Version);
    }

    [Fact]
    public void TheTermsDoNotChangeWhatTheClientSees()
    {
        var quotation = _prices.UnpricedQuotation();
        var milestones = WithApproval();
        Price(quotation, _prices.Edit(milestones, billing: ProjectBillingMode.Executed));
        var before = JsonSerializer.Serialize(ProjectPricingFixtures.ClientViewOf(quotation) with { Version = 0 });
        var totalsBefore = (quotation.Subtotal, quotation.TaxAmount, quotation.Total);

        Price(quotation, _prices.Edit(milestones, billing: ProjectBillingMode.Executed) with { CutDay = 15, AdvanceRequired = true });

        var after = JsonSerializer.Serialize(ProjectPricingFixtures.ClientViewOf(quotation) with { Version = 0 });
        Assert.Equal(before, after);
        Assert.Equal(totalsBefore, (quotation.Subtotal, quotation.TaxAmount, quotation.Total));
    }
}
