using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.UnitTests.PreInvoicePdfSamples;

namespace Modules.Projects.UnitTests;

public sealed class ProjectPreInvoicePdfMapperTests
{
    [Fact]
    public void AMilestoneIsOneLineWithTheAmountsOfTheCharge()
    {
        var document = ProjectPreInvoicePdfMapper.Map(Milestone());

        Assert.Equal("7", document.Number);
        Assert.Equal("23/12/2026", document.IssuedOn);
        var line = Assert.Single(document.Lines);
        Assert.Equal(new ProjectPreInvoicePdfLine(null, "Anticipo", null, null, null, "US$ 4.000.000,00"), line);
        Assert.False(document.ShowsHours);
        Assert.Null(document.Period);
        Assert.Equal("US$ 4.000.000,00", document.Totals.Subtotal);
        Assert.Equal("US$ 3.000.000,00", document.Totals.TaxableBase);
        Assert.Equal("US$ 1.000.000,00", document.Totals.ExemptBase);
        Assert.Equal(new ProjectPreInvoicePdfTax("IVA", "US$ 570.000,00"), Assert.Single(document.Totals.Taxes));
        Assert.Equal("US$ 4.570.000,00", document.Totals.Total);
        Assert.Null(document.Totals.Gross);
        Assert.Null(document.Totals.Advance);
        Assert.Null(document.Totals.AdvanceTaxable);
        Assert.Null(document.Totals.AdvanceExempt);
    }

    [Fact]
    public void ACustomerOrCompanyWithoutADocumentPrintsOnlyItsName()
    {
        var document = ProjectPreInvoicePdfMapper.Map(Milestone() with
        {
            Customer = new ProjectPreInvoicePdfParty("Verde Esencial S.A.S.", "NIT", "900.123.456-1"),
            Company = new ProjectPreInvoicePdfParty("QCode S.A.S.", null, null),
        });

        Assert.Equal("NIT 900.123.456-1", document.CustomerIdentification);
        Assert.Equal("Verde Esencial S.A.S.", document.CustomerName);
        Assert.Equal(string.Empty, document.CompanyIdentification);
        Assert.Equal("QCode S.A.S.", document.CompanyName);
    }

    [Fact]
    public void TheAccountIsTheOneOfThePreInvoice()
    {
        var document = ProjectPreInvoicePdfMapper.Map(Milestone());
        var without = ProjectPreInvoicePdfMapper.Map(Milestone() with { Account = null });

        Assert.Equal(new ProjectPreInvoicePdfAccount("Bancolombia", "100-USD", "USD"), document.Account);
        Assert.Null(without.Account);
    }

    [Theory]
    [InlineData(ProjectPreInvoiceStatus.Generated, "Generada", null, null)]
    [InlineData(ProjectPreInvoiceStatus.Sent, "Enviada", null, null)]
    [InlineData(ProjectPreInvoiceStatus.Accepted, "Aceptada", null, null)]
    [InlineData(
        ProjectPreInvoiceStatus.ChangesRequested, "Con cambios pedidos",
        "El cliente pidió cambios: esta prefactura ya no es válida.", "CON CAMBIOS")]
    [InlineData(ProjectPreInvoiceStatus.Voided, "Anulada", "Esta prefactura está anulada y no es válida.", "ANULADA")]
    public void OnlyWhatIsNoLongerValidCarriesANotice(
        ProjectPreInvoiceStatus status, string label, string? notice, string? watermark)
    {
        var document = ProjectPreInvoicePdfMapper.Map(Milestone() with { Status = status });

        Assert.Equal(label, document.StatusLabel);
        Assert.Equal(notice, document.Notice);
        Assert.Equal(watermark, document.Watermark);
    }
}

/// <summary>Los datos de una prefactura tal como los junta el builder; las pruebas de la plantilla salen de aquí mismo.</summary>
internal static class PreInvoicePdfSamples
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    public static ProjectPreInvoicePdfSource Milestone() =>
        Source(
            Detail(
                "USD",
                Charge(
                    "Milestone", "Anticipo",
                    @base: 4_000_000m, taxable: 3_000_000m, exempt: 1_000_000m, tax: 570_000m, total: 4_570_000m)),
            new ProjectBillingAccount("Bancolombia", "100-USD", "USD"));

    public static ProjectPreInvoicePdfSource Source(ProjectChargeDetailDto detail, ProjectBillingAccount? account) =>
        new(
            7,
            ProjectPreInvoiceStatus.Generated,
            new DateTimeOffset(2026, 12, 24, 3, 0, 0, TimeSpan.Zero),
            account,
            detail,
            "Tienda en línea",
            new ProjectPreInvoicePdfParty("Verde Esencial S.A.S.", "NIT", "900.123.456-1"),
            new ProjectPreInvoicePdfParty("QCode S.A.S.", "NIT", "901.000.000-2"),
            Logo: null,
            Regional: null,
            Bogota);

    public static ProjectChargeDto Charge(
        string kind, string concept, decimal @base, decimal taxable, decimal exempt, decimal tax, decimal total,
        DateOnly? from = null, DateOnly? to = null) =>
        new(
            Guid.CreateVersion7(), 3, kind, "Confirmed", concept, @base, taxable, exempt, tax, total, null, from, to,
            null, null, null, null, new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero), null, [], 1);

    public static ProjectChargeDetailDto Detail(
        string currency,
        ProjectChargeDto charge,
        IReadOnlyList<ProjectChargeLineDto>? lines = null,
        IReadOnlyList<ProjectChargeTaxDto>? taxes = null,
        ProjectAdvanceDto? advance = null) =>
        new(charge, currency, new ProjectBillingCompanyDto(Guid.CreateVersion7(), "QCode S.A.S.", true), lines ?? [], [], [], taxes ?? [], advance);
}
