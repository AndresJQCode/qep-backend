using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Las líneas de la factura de un cobro, al centavo con él (spec 2026-12-23, tarjeta 676). Todas las cifras están hechas a mano.</summary>
public sealed class ProjectInvoiceLinesTests
{
    // Ids fijos: con la misma tasa, el orden de las líneas es el del id del tipo.
    private static readonly Guid Development = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Design = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Training = Guid.Parse("00000000-0000-0000-0000-000000000003");

    private static ProjectInvoiceService Service(Guid id, int tax, decimal value) =>
        new(id, id == Development ? "Desarrollo" : id == Design ? "Diseño" : "Capacitación", Guid.CreateVersion7(), true, tax, value);

    private static ProjectChargeAmounts Amounts(decimal taxable, decimal exempt, decimal tax) =>
        new(taxable + exempt, taxable, exempt, tax);

    private static (Guid, decimal, decimal)[] Facts(IReadOnlyList<ProjectInvoiceLine> lines) =>
        lines.Select(line => (line.Service.ServiceTypeId, line.Base, line.TaxAmount)).ToArray();

    private static decimal TotalOf(IReadOnlyList<ProjectInvoiceLine> lines) => lines.Sum(line => line.Base + line.TaxAmount);

    [Fact]
    public void TheScreenExampleWithTheAdvanceIsExact()
    {
        var lines = ProjectInvoiceLines.OfHours(
            [Service(Development, 19, 480_000m), Service(Training, 0, 5_280_000m)],
            new ProjectAdvanceSplit(333_333.33m, 3_666_666.67m),
            Amounts(146_666.67m, 1_613_333.33m, 27_866.67m));

        Assert.Equal([(Development, 146_666.67m, 27_866.67m), (Training, 1_613_333.33m, 0m)], Facts(lines));
        Assert.Equal(1_787_866.67m, TotalOf(lines));
    }

    [Fact]
    public void WithoutAnAdvanceEachTypeIsItsHours()
    {
        var lines = ProjectInvoiceLines.OfHours(
            [Service(Development, 19, 142_500m)], ProjectAdvanceSplit.None, Amounts(142_500m, 0m, 27_075m));

        Assert.Equal([(Development, 142_500m, 27_075m)], Facts(lines));
        Assert.Equal(169_575m, TotalOf(lines));
    }

    [Fact]
    public void TwoTypesOfTheSameRateShareTheDiscount()
    {
        var lines = ProjectInvoiceLines.OfHours(
            [Service(Development, 19, 300_000m), Service(Design, 19, 100_000m)],
            new ProjectAdvanceSplit(100_000m, 0m),
            Amounts(300_000m, 0m, 57_000m));

        Assert.Equal([(Development, 225_000m, 42_750m), (Design, 75_000m, 14_250m)], Facts(lines));
        Assert.Equal(357_000m, TotalOf(lines));
    }

    [Fact]
    public void AMilestoneSharesItsBasesByWhatWasQuoted()
    {
        var lines = ProjectInvoiceLines.OfAmounts(
            [Service(Development, 19, 6_000_000m), Service(Design, 19, 2_000_000m), Service(Training, 0, 2_000_000m)],
            Amounts(2_400_000m, 600_000m, 456_000m));

        Assert.Equal(
            [(Development, 1_800_000m, 342_000m), (Design, 600_000m, 114_000m), (Training, 600_000m, 0m)], Facts(lines));
        Assert.Equal(3_456_000m, TotalOf(lines));
    }

    [Fact]
    public void TwoRatesComeOutOfTheTax()
    {
        // Lo cotizado es mitad y mitad, pero el IVA del cobro dice cuánto va a cada tasa.
        var lines = ProjectInvoiceLines.OfAmounts(
            [Service(Design, 5, 1_000_000m), Service(Development, 19, 1_000_000m)], Amounts(1_500_000m, 0m, 215_000m));

        Assert.Equal([(Development, 1_000_000m, 190_000m), (Design, 500_000m, 25_000m)], Facts(lines));
        Assert.Equal(1_715_000m, TotalOf(lines));
    }

    // Tarjeta 731: con tres tasas el IVA del cobro no alcanza para despejarlas; las bases congeladas sí.
    [Fact]
    public void ThreeRatesUseTheirFrozenBases()
    {
        var lines = ProjectInvoiceLines.OfTaxedBases(
            [Service(Design, 5, 600_000m), Service(Development, 19, 1_000_000m), Service(Training, 8, 200_000m)],
            [new(19, 1_000_000m), new(8, 100_000m), new(5, 300_000m)],
            Amounts(1_400_000m, 0m, 213_000m));

        Assert.Equal(
            [(Development, 1_000_000m, 190_000m), (Training, 100_000m, 8_000m), (Design, 300_000m, 15_000m)], Facts(lines));
        Assert.Equal(1_613_000m, TotalOf(lines));
    }

    [Fact]
    public void ACentIsStillFoundWithThreeRates()
    {
        // Los redondeos dan 74.666,66: el centavo que falta sale de partir la línea del 19 %.
        var lines = ProjectInvoiceLines.OfTaxedBases(
            [Service(Development, 19, 1m), Service(Training, 8, 1m), Service(Design, 5, 1m)],
            [new(19, 333_333.33m), new(8, 100_000.01m), new(5, 66_666.66m)],
            Amounts(500_000m, 0m, 74_666.67m));

        Assert.Equal(
            [
                (Development, 166_666.66m, 31_666.67m), (Development, 166_666.67m, 31_666.67m),
                (Training, 100_000.01m, 8_000m), (Design, 66_666.66m, 3_333.33m),
            ],
            Facts(lines));
        Assert.Equal(574_666.67m, TotalOf(lines));
    }

    [Fact]
    public void TwoTypesOfOneRateShareItsBase()
    {
        var lines = ProjectInvoiceLines.OfTaxedBases(
            [Service(Development, 19, 300_000m), Service(Design, 19, 100_000m)],
            [new(19, 200_000m)],
            Amounts(200_000m, 0m, 38_000m));

        Assert.Equal([(Development, 150_000m, 28_500m), (Design, 50_000m, 9_500m)], Facts(lines));
    }

    [Fact]
    public void ABreakdownThatDoesNotAddUpIsBrokenData() =>
        Assert.Throws<InvalidOperationException>(() => ProjectInvoiceLines.OfTaxedBases(
            [Service(Development, 19, 1m)], [new(19, 100m)], Amounts(101m, 0m, 19m)));

    [Fact]
    public void ARateWithoutAnyServiceIsBrokenData() =>
        Assert.Throws<InvalidOperationException>(() => ProjectInvoiceLines.OfTaxedBases(
            [Service(Development, 19, 1m)], [new(19, 100m), new(5, 100m)], Amounts(200m, 0m, 24m)));

    [Fact]
    public void ACentOfTaxSplitsTheLineInTwo()
    {
        var lines = ProjectInvoiceLines.OfAmounts(
            [Service(Development, 19, 1m)], Amounts(3_333_333.33m, 0m, 633_333.34m));

        Assert.Equal(
            [(Development, 1_666_666.66m, 316_666.67m), (Development, 1_666_666.67m, 316_666.67m)], Facts(lines));
        Assert.Equal(3_966_666.67m, TotalOf(lines));
    }

    [Fact]
    public void TheTaxThatCannotBeMatchedIsNotHidden()
    {
        var lines = ProjectInvoiceLines.OfAmounts([Service(Development, 19, 1m)], Amounts(100_000m, 0m, 19_500m));

        Assert.Equal([(Development, 100_000m, 19_000m)], Facts(lines));
        Assert.Equal(119_000m, TotalOf(lines));
    }

    [Fact]
    public void AServiceDiscountedToZeroHasNoLine()
    {
        var lines = ProjectInvoiceLines.OfHours(
            [Service(Development, 19, 100_000m), Service(Training, 0, 50_000m)],
            new ProjectAdvanceSplit(0m, 50_000m),
            Amounts(100_000m, 0m, 19_000m));

        Assert.Equal([(Development, 100_000m, 19_000m)], Facts(lines));
    }

    [Fact]
    public void AnExemptChargeHasNoTax()
    {
        var lines = ProjectInvoiceLines.OfAmounts([Service(Training, 0, 2_000_000m)], Amounts(0m, 600_000m, 0m));

        Assert.Equal([(Training, 600_000m, 0m)], Facts(lines));
        Assert.Equal(600_000m, TotalOf(lines));
    }

    [Fact]
    public void ABaseWithoutAnyServiceOfItsSideIsBrokenData()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ProjectInvoiceLines.OfAmounts([Service(Training, 0, 2_000_000m)], Amounts(1_000m, 0m, 190m)));
    }

    // Seis tipos a la misma tasa y tres centavos de diferencia: partir sólo la línea mayor no alcanza.
    [Fact]
    public void ThreeCentsAreSharedAmongSeveralLines()
    {
        int[] quoted = [2, 19, 2, 11, 19, 2];
        var services = quoted
            .Select((value, index) => Service(Guid.Parse($"00000000-0000-0000-0000-00000000010{index}"), 19, value))
            .ToList();

        var lines = ProjectInvoiceLines.OfAmounts(services, Amounts(1_577_160_921.50m, 0m, 299_660_575.08m));

        Assert.Equal((1_577_160_921.50m, 299_660_575.08m), (lines.Sum(line => line.Base), lines.Sum(line => line.TaxAmount)));
    }

    // Barrido con semilla fija: hasta ocho tipos, el IVA del cobro calculado sobre la base entera y hasta un centavo corrido.
    [Fact]
    public void TheLinesAddUpToTheChargeForManyShapes()
    {
        var random = new Random(676);
        for (var run = 0; run < 2_000; run++)
        {
            var services = Enumerable.Range(0, random.Next(2, 9))
                .Select(index => Service(
                    Guid.Parse($"00000000-0000-0000-0000-00000000020{index}"), 19, random.Next(1, 1_000_000)))
                .ToList();
            var taxable = random.NextInt64(10_000_000, 200_000_000_000) / 100m;
            var tax = Math.Round(taxable * 0.19m, 2, MidpointRounding.AwayFromZero) + random.Next(-1, 2) / 100m;

            var lines = ProjectInvoiceLines.OfAmounts(services, Amounts(taxable, 0m, tax));

            Assert.Equal((run, taxable, tax), (run, lines.Sum(line => line.Base), lines.Sum(line => line.TaxAmount)));
            Assert.All(lines, line => Assert.Equal(
                Math.Round(line.Base * 0.19m, 2, MidpointRounding.AwayFromZero), line.TaxAmount));
        }
    }
}
