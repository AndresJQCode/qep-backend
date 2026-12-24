using System.Text.Json;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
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
            Customer = new ProjectPreInvoiceDocumentParty("Verde Esencial S.A.S.", "NIT", "900.123.456-1"),
            Company = new ProjectPreInvoiceDocumentParty("QCode S.A.S.", null, null),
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

    [Fact]
    public void HoursAreTheLinesOfTheChargeWithoutRateNorPerson()
    {
        var document = ProjectPreInvoicePdfMapper.Map(Hours(
            [Line("Talleres", 90, 19, 142_500m), Line("Ajustes", 20, 0, 31_667m)],
            Charge("Executed", "Horas", @base: 174_167m, taxable: 142_500m, exempt: 31_667m, tax: 27_075m, total: 201_242m,
                from: new DateOnly(2026, 12, 1), to: new DateOnly(2026, 12, 20)),
            [new ProjectChargeTaxDto(19, 142_500m, 27_075m), new ProjectChargeTaxDto(0, 31_667m, 0m)]));

        Assert.True(document.ShowsHours);
        Assert.Equal(
            new ProjectPreInvoicePdfLine("15/12/2026", "WEB-4 Talleres", "Desarrollo", "1:30", "19 %", "$ 142.500"),
            document.Lines[0]);
        Assert.Equal("0:20", document.Lines[1].Hours);
        Assert.Equal("01/12/2026 a 20/12/2026", document.Period);
        Assert.Null(document.Totals.Gross);
        var json = JsonSerializer.Serialize(document);
        Assert.DoesNotContain("95.000", json, StringComparison.Ordinal);
        Assert.DoesNotContain("95000", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Laura Gómez", json, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAdvanceRowsMakeTheAccountsClose()
    {
        var totals = ProjectPreInvoicePdfMapper.Map(HoursWithAdvance()).Totals;

        Assert.Equal("$ 5.760.000,00", totals.Gross);
        Assert.Equal("-$ 2.000.000,00", totals.Advance);
        Assert.Equal("-$ 166.666,67", totals.AdvanceTaxable);
        Assert.Equal("-$ 1.833.333,33", totals.AdvanceExempt);
        Assert.Equal("$ 3.760.000,00", totals.Subtotal);
        Assert.Equal("$ 313.333,33", totals.TaxableBase);
        Assert.Equal("$ 3.446.666,67", totals.ExemptBase);
        Assert.Equal(new ProjectPreInvoicePdfTax("IVA 19 %", "$ 59.533,33"), Assert.Single(totals.Taxes));
        Assert.Equal("$ 3.819.533,33", totals.Total);
    }

    [Fact]
    public void CentsShowInTheWholeDocumentOrNowhere()
    {
        var whole = ProjectPreInvoicePdfMapper.Map(Hours(
            [Line("Talleres", 90, 19, 142_500m)],
            Charge("Executed", "Horas", 142_500m, 142_500m, 0m, 27_075m, 169_575m),
            [new ProjectChargeTaxDto(19, 142_500m, 27_075m)]));
        var cents = ProjectPreInvoicePdfMapper.Map(Hours(
            [Line("Talleres", 90, 19, 142_500m)],
            Charge("Executed", "Horas", 142_500m, 142_500m, 0m, 27_075.5m, 169_575.5m),
            [new ProjectChargeTaxDto(19, 142_500m, 27_075.5m)]));

        Assert.Equal("$ 142.500", whole.Lines[0].Value);
        Assert.Equal("$ 169.575", whole.Totals.Total);
        Assert.Equal("$ 142.500,00", cents.Lines[0].Value);
        Assert.Equal("$ 142.500,00", cents.Totals.Subtotal);
        Assert.Equal("$ 27.075,50", Assert.Single(cents.Totals.Taxes).Amount);
        Assert.Equal("$ 169.575,50", cents.Totals.Total);
    }

    [Fact]
    public void AnAdvanceThatCoversEverythingLeavesZero()
    {
        var totals = ProjectPreInvoicePdfMapper.Map(Hours(
            [Line("Talleres", 90, 19, 142_500m)],
            Charge("Executed", "Horas", 0m, 0m, 0m, 0m, 0m),
            [new ProjectChargeTaxDto(19, 0m, 0m)],
            new ProjectAdvanceDto(142_500m, new DateOnly(2026, 11, 1), 0m, 142_500m, 142_500m, 0m, 0m))).Totals;

        Assert.Equal("$ 142.500", totals.Gross);
        Assert.Equal("-$ 142.500", totals.Advance);
        Assert.Null(totals.AdvanceTaxable);
        Assert.Null(totals.AdvanceExempt);
        Assert.Equal("$ 0", totals.Subtotal);
        Assert.Equal("$ 0", totals.Total);
    }

    // Tarjeta 668: un cobro de lo fuera del alcance es por horas, como uno por lo ejecutado, y no tiene período.
    [Fact]
    public void AnOutOfScopeChargeListsItsHours()
    {
        var document = ProjectPreInvoicePdfMapper.Map(Hours(
            [Line("Filtro", 60, 19, 95_000m), Line("Sede", 30, 19, 47_500m)],
            Charge("OutOfScope", "Fuera del alcance cotizado", 142_500m, 142_500m, 0m, 27_075m, 169_575m),
            [new ProjectChargeTaxDto(19, 142_500m, 27_075m)]));

        Assert.True(document.ShowsHours);
        Assert.Equal(2, document.Lines.Count);
        Assert.Null(document.Period);
        Assert.Contains("19", Assert.Single(document.Totals.Taxes).Label, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRegionalFormatOfTheTenantIsUsed()
    {
        var document = ProjectPreInvoicePdfMapper.Map(HoursWithAdvance() with
        {
            Regional = new TenantRegionalSettings(
                "America/Bogota", TenantDateFormats.IsoDate, "COP", TenantNumberFormats.DotDecimal),
        });

        Assert.Equal("$ 3,819,533.33", document.Totals.Total);
        Assert.Equal("2026-12-23", document.IssuedOn);
    }
}

/// <summary>Los datos de una prefactura tal como los junta el builder; las pruebas de la plantilla salen de aquí mismo.</summary>
internal static class PreInvoicePdfSamples
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    public static ProjectPreInvoiceDocumentSource Milestone() =>
        Source(
            Detail(
                "USD",
                Charge(
                    "Milestone", "Anticipo",
                    @base: 4_000_000m, taxable: 3_000_000m, exempt: 1_000_000m, tax: 570_000m, total: 4_570_000m)),
            new ProjectBillingAccount("Bancolombia", "100-USD", "USD"));

    public static ProjectPreInvoiceDocumentSource Source(ProjectChargeDetailDto detail, ProjectBillingAccount? account) =>
        new(
            7,
            ProjectPreInvoiceStatus.Generated,
            new DateTimeOffset(2026, 12, 24, 3, 0, 0, TimeSpan.Zero),
            account,
            detail,
            "Tienda en línea",
            new ProjectPreInvoiceDocumentParty("Verde Esencial S.A.S.", "NIT", "900.123.456-1"),
            new ProjectPreInvoiceDocumentParty("QCode S.A.S.", "NIT", "901.000.000-2"),
            Regional: null,
            Bogota);

    public static ProjectChargeDto Charge(
        string kind, string concept, decimal @base, decimal taxable, decimal exempt, decimal tax, decimal total,
        DateOnly? from = null, DateOnly? to = null) =>
        new(
            Guid.CreateVersion7(), 3, kind, "Confirmed", concept, "COP", @base, taxable, exempt, tax, total, null, from, to,
            null, null, null, null, null, null, null, new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero), null, [], 1);

    public static ProjectChargeDetailDto Detail(
        string currency,
        ProjectChargeDto charge,
        IReadOnlyList<ProjectChargeLineDto>? lines = null,
        IReadOnlyList<ProjectChargeTaxDto>? taxes = null,
        ProjectAdvanceDto? advance = null) =>
        new(charge, currency, new ProjectBillingCompanyDto(Guid.CreateVersion7(), "QCode S.A.S.", true), lines ?? [], [], [], taxes ?? [], advance, CutDay: null, NextCutOn: null);

    public static ProjectChargeLineDto Line(string title, int minutes, int taxPercentage, decimal value) =>
        new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "WEB-4", title, null, null, Guid.CreateVersion7(), "Laura Gómez",
            Guid.CreateVersion7(), "Desarrollo", new DateOnly(2026, 12, 15), minutes, 95_000m, "Quoted", Guid.CreateVersion7(),
            "Consultoría", taxPercentage, value, Included: true, Late: false);

    public static ProjectPreInvoiceDocumentSource Hours(
        IReadOnlyList<ProjectChargeLineDto> lines,
        ProjectChargeDto charge,
        IReadOnlyList<ProjectChargeTaxDto> taxes,
        ProjectAdvanceDto? advance = null) =>
        Source(Detail("COP", charge, lines, taxes, advance), new ProjectBillingAccount("Bancolombia", "100-200", "COP"));

    /// <summary>480.000 al 19 % y 5.280.000 exentos, con un anticipo de 2.000.000 repartido entre las dos bases.</summary>
    public static ProjectPreInvoiceDocumentSource HoursWithAdvance() =>
        Hours(
            [Line("Talleres", 90, 19, 480_000m), Line("Ajustes", 3_960, 0, 5_280_000m)],
            Charge("Executed", "Horas", 3_760_000m, 313_333.33m, 3_446_666.67m, 59_533.33m, 3_819_533.33m),
            [new ProjectChargeTaxDto(19, 313_333.33m, 59_533.33m), new ProjectChargeTaxDto(0, 3_446_666.67m, 0m)],
            new ProjectAdvanceDto(
                2_000_000m, new DateOnly(2026, 11, 1), 0m, 2_000_000m, 166_666.67m, 1_833_333.33m, 0m));
}
