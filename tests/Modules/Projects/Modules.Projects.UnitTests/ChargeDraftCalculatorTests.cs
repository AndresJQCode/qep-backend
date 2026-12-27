using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El cálculo de un borrador de cobro (spec 2026-12-23, tarjeta 650). Las cifras están hechas a mano: tarifa 95.000 por hora e IVA 19 %;
/// 90 minutos son 142.500,00 y 20 minutos 31.666,67.</summary>
public sealed class ChargeDraftCalculatorTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Nobody = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Discovery = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Consulting = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid Exempt = Guid.Parse("01900000-0000-7000-8000-0000000000c2");
    private static readonly DateOnly PeriodFrom = new(2026, 12, 16);

    private static readonly Dictionary<Guid, ChargeServiceType> ServiceTypes = new()
    {
        [Consulting] = new ChargeServiceType(Consulting, "Consultoría", 19),
        [Exempt] = new ChargeServiceType(Exempt, "Capacitación", 0),
    };

    // Walter es «Desarrollo» (cotizado a 95.000); Lina, «Diseño», sin tarifa en COP.
    private static ProjectMemberRates Rates() =>
        new(
            new ProjectRateCard(
                [
                    ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 80_000m)), "COP", false, 1, DateTimeOffset.UtcNow),
                    ProjectRole.Create(Tenant, Designer, "Diseño", RoleRates.Of(("USD", 30m)), "COP", false, 2, DateTimeOffset.UtcNow),
                ],
                new Dictionary<Guid, decimal> { [Developer] = 95_000m },
                "COP",
                "COP"),
            new Dictionary<Guid, Guid> { [Walter] = Developer, [Lina] = Designer });

    private static ClaimedHour Hour(
        int minutes, Guid? member = null, Guid? serviceType = null, DateOnly? date = null, Guid? epic = null, bool noServiceType = false) =>
        new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Talleres", epic, member ?? Walter, date ?? PeriodFrom, minutes,
            noServiceType ? null : serviceType ?? Consulting);

    private static ProjectChargeDraft Compute(
        IReadOnlyList<ClaimedHour> hours, bool itemizesVat = true, params ChargePhaseInput[] phases) =>
        ChargeDraftCalculator.Compute(hours, new HashSet<Guid>(), Rates(), ServiceTypes, itemizesVat, PeriodFrom, phases, 0m);

    private static ProjectChargeDraft ComputeWithout(
        IReadOnlyList<ClaimedHour> hours, IReadOnlyList<ClaimedHour> excluded, params ChargePhaseInput[] phases) =>
        ChargeDraftCalculator.Compute(
            hours, excluded.Select(hour => hour.EntryId).ToHashSet(), Rates(), ServiceTypes, true, PeriodFrom, phases, 0m);

    private static ProjectChargeDraft ComputeWithAdvance(
        IReadOnlyList<ClaimedHour> hours, decimal advanceAvailable, params ChargePhaseInput[] phases) =>
        ChargeDraftCalculator.Compute(
            hours, new HashSet<Guid>(), Rates(), ServiceTypes, true, PeriodFrom, phases, advanceAvailable);

    // El ejemplo de la mesa 16 (tarjeta 655): 480.000 gravadas al 19 % y 5.280.000 exentas, con un anticipo de 4.000.000. Las dos columnas de
    // la tabla del spec: lo que se guarda, al centavo, y lo mismo en pesos enteros.
    [Fact]
    public void TheExampleOfTheScreenIsExactToTheCent()
    {
        var rates = new ProjectMemberRates(
            new ProjectRateCard(
                [ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 120_000m)), "COP", false, 1, DateTimeOffset.UtcNow)],
                new Dictionary<Guid, decimal>(),
                "COP",
                "COP"),
            new Dictionary<Guid, Guid> { [Walter] = Developer });

        var draft = ChargeDraftCalculator.Compute(
            [Hour(240), Hour(2_640, serviceType: Exempt)], new HashSet<Guid>(), rates, ServiceTypes, true, PeriodFrom, [], 4_000_000m);

        Assert.Equal(4_000_000m, draft.AdvanceApplied);
        Assert.Equal(new ProjectChargeAmounts(1_760_000.00m, 146_666.67m, 1_613_333.33m, 27_866.67m), draft.Amounts);
        Assert.Equal(1_787_866.67m, draft.Amounts.Total);
        static decimal Pesos(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
        Assert.Equal(146_667m, Pesos(draft.Amounts.TaxableBase));
        Assert.Equal(1_613_333m, Pesos(draft.Amounts.ExemptBase));
        Assert.Equal(1_760_000m, Pesos(draft.Amounts.Base));
        Assert.Equal(27_867m, Pesos(draft.Amounts.TaxAmount));
        Assert.Equal(1_787_867m, Pesos(draft.Amounts.Total));
        Assert.Equal(333_333m, Pesos(480_000m - draft.Amounts.TaxableBase));
        Assert.Equal(3_666_667m, Pesos(5_280_000m - draft.Amounts.ExemptBase));
        Assert.Equal(new ProjectAdvanceSplit(333_333.33m, 3_666_666.67m), draft.AdvanceSplit);
        Assert.Equal(4_000_000m, draft.AdvanceSplit.Total);
    }

    [Fact]
    public void SeveralRatesShareTheAdvanceAndTheTiedCentGoesToTheExemptBase()
    {
        var reduced = Guid.Parse("01900000-0000-7000-8000-0000000000c3");
        var types = new Dictionary<Guid, ChargeServiceType>(ServiceTypes) { [reduced] = new ChargeServiceType(reduced, "Soporte", 5) };

        var draft = ChargeDraftCalculator.Compute(
            [Hour(60), Hour(60, serviceType: reduced), Hour(60, serviceType: Exempt)],
            new HashSet<Guid>(), Rates(), types, true, PeriodFrom, [], 100_000m);

        Assert.Equal(
            [
                new ChargeDraftTax(0, 61_666.66m, 0m),
                new ChargeDraftTax(5, 61_666.67m, 3_083.33m),
                new ChargeDraftTax(19, 61_666.67m, 11_716.67m),
            ],
            draft.Taxes);
        Assert.Equal(new ProjectChargeAmounts(185_000.00m, 123_333.34m, 61_666.66m, 14_800.00m), draft.Amounts);
        Assert.Equal(199_800.00m, draft.Amounts.Total);
        Assert.Equal(new ProjectAdvanceSplit(66_666.66m, 33_333.34m), draft.AdvanceSplit);
        Assert.Equal(100_000m, draft.AdvanceSplit.Total);
    }

    [Fact]
    public void AnAdvanceLargerThanTheHoursLeavesTheChargeInZero()
    {
        var draft = ComputeWithAdvance([Hour(90), Hour(20)], 500_000m);

        Assert.Equal(174_166.67m, draft.AdvanceApplied);
        Assert.Equal(new ProjectChargeAmounts(0m, 0m, 0m, 0m), draft.Amounts);
        Assert.Equal(new ChargeDraftTax(19, 0m, 0m), Assert.Single(draft.Taxes));
    }

    [Fact]
    public void OnlyTheIncludedLinesAreDiscounted()
    {
        var kept = Hour(90);
        var excluded = Hour(20);

        var draft = ChargeDraftCalculator.Compute(
            [kept, excluded], new HashSet<Guid> { excluded.EntryId }, Rates(), ServiceTypes, true, PeriodFrom, [], 500_000m);

        Assert.Equal(142_500.00m, draft.AdvanceApplied);
        Assert.Equal(new ProjectAdvanceSplit(142_500m, 0m), draft.AdvanceSplit);
    }

    [Fact]
    public void WithoutVatTheWholeAdvanceComesFromTheExemptBase()
    {
        var draft = ChargeDraftCalculator.Compute(
            [Hour(90)], new HashSet<Guid>(), Rates(), ServiceTypes, false, PeriodFrom, [], 100_000m);

        Assert.Equal(new ProjectAdvanceSplit(0m, 100_000m), draft.AdvanceSplit);
    }

    [Fact]
    public void WithoutAnAdvanceNothingIsSplit()
    {
        var draft = Compute([Hour(90), Hour(60, serviceType: Exempt)]);

        Assert.Equal(new ProjectAdvanceSplit(0m, 0m), draft.AdvanceSplit);
    }

    [Fact]
    public void TheAdvanceDoesNotTouchLinesNorPhases()
    {
        var draft = ComputeWithAdvance(
            [Hour(90, epic: Discovery)], 100_000m, new ChargePhaseInput(Discovery, "Descubrimiento", 950_000m, 0m));

        Assert.Equal(142_500.00m, Assert.Single(draft.Lines).Value);
        Assert.Equal(142_500.00m, Assert.Single(draft.Phases).ThisCharge);
        Assert.Equal(42_500.00m, draft.Amounts.Base);
        Assert.Equal(8_075.00m, draft.Amounts.TaxAmount);
    }

    [Fact]
    public void AnExcludedLineIsShownButDoesNotCount()
    {
        var kept = Hour(90, epic: Discovery);
        var excluded = Hour(20, epic: Discovery);

        var draft = ComputeWithout(
            [kept, excluded], [excluded], new ChargePhaseInput(Discovery, "Descubrimiento", 950_000m, 0m));

        var lines = draft.Lines.ToDictionary(line => line.Hour.EntryId);
        Assert.Equal(2, lines.Count);
        Assert.True(lines[kept.EntryId].Included);
        Assert.False(lines[excluded.EntryId].Included);
        Assert.Equal(31_666.67m, lines[excluded.EntryId].Value);
        Assert.Equal(new ProjectChargeAmounts(142_500.00m, 142_500.00m, 0m, 27_075.00m), draft.Amounts);
        Assert.Equal(169_575.00m, draft.Amounts.Total);
        Assert.Equal(new ChargeDraftTax(19, 142_500.00m, 27_075.00m), Assert.Single(draft.Taxes));
        Assert.Equal(142_500.00m, Assert.Single(draft.Phases).ThisCharge);
    }

    [Fact]
    public void ExcludingEverythingLeavesTheTotalInZero()
    {
        var first = Hour(90);
        var second = Hour(20);

        var draft = ComputeWithout([first, second], [first, second]);

        Assert.Equal(new ProjectChargeAmounts(0m, 0m, 0m, 0m), draft.Amounts);
        Assert.Empty(draft.Taxes);
        Assert.Equal(2, draft.Lines.Count);
    }

    [Fact]
    public void EachEntryIsRoundedAndTheTaxGoesByServiceType()
    {
        var draft = Compute([Hour(90), Hour(20)]);

        Assert.Equal([142_500.00m, 31_666.67m], draft.Lines.Select(line => line.Value).OrderByDescending(value => value));
        Assert.Equal(new ProjectChargeAmounts(174_166.67m, 174_166.67m, 0m, 33_091.67m), draft.Amounts);
        Assert.Equal(207_258.34m, draft.Amounts.Total);
        Assert.Equal(new ChargeDraftTax(19, 174_166.67m, 33_091.67m), Assert.Single(draft.Taxes));
    }

    [Fact]
    public void AnExemptServiceTypeGoesToTheExemptBase()
    {
        var draft = Compute([Hour(90), Hour(60, serviceType: Exempt)]);

        Assert.Equal(new ProjectChargeAmounts(237_500m, 142_500m, 95_000m, 27_075m), draft.Amounts);
        Assert.Equal([0, 19], draft.Taxes.Select(tax => tax.TaxPercentage));
    }

    [Fact]
    public void ACompanyThatDoesNotChargeVatPutsNoTaxOnAnyLine()
    {
        var draft = Compute([Hour(90), Hour(20)], itemizesVat: false);

        Assert.All(draft.Lines, line => Assert.Equal(0, line.TaxPercentage));
        Assert.Equal(new ProjectChargeAmounts(174_166.67m, 0m, 174_166.67m, 0m), draft.Amounts);
    }

    [Fact]
    public void EveryUnpriceableEntrySaysOneReasonAndStaysOutOfTheTotal()
    {
        var noRole = Hour(60, Nobody);
        var noRate = Hour(60, Lina);
        var noType = Hour(60, noServiceType: true);
        var gone = Hour(60, serviceType: Guid.CreateVersion7());
        var noRoleNoType = Hour(60, Nobody, noServiceType: true);

        var draft = Compute([noRole, noRate, noType, gone, noRoleNoType, Hour(60)]);

        var reasons = draft.Unpriceable.ToDictionary(hour => hour.Hour.EntryId, hour => hour.Reason);
        Assert.Equal(UnpriceableReason.NoRole, reasons[noRole.EntryId]);
        Assert.Equal(UnpriceableReason.NoRate, reasons[noRate.EntryId]);
        Assert.Equal(UnpriceableReason.NoServiceType, reasons[noType.EntryId]);
        Assert.Equal(UnpriceableReason.NoServiceType, reasons[gone.EntryId]);
        Assert.Equal(UnpriceableReason.NoRole, reasons[noRoleNoType.EntryId]);
        Assert.Single(draft.Lines);
        Assert.Equal(95_000m, draft.Amounts.Base);
    }

    [Fact]
    public void AnUnpriceableEntrySaysWhetherItWasExcluded()
    {
        var noRole = Hour(60, Nobody);
        var noRate = Hour(60, Lina);
        var noType = Hour(60, noServiceType: true);
        var kept = Hour(60, Lina);
        var priced = Hour(60);

        var draft = ComputeWithout([noRole, noRate, noType, kept, priced], [noRole, noRate, noType]);

        var excluded = draft.Unpriceable.ToDictionary(hour => hour.Hour.EntryId, hour => hour.Excluded);
        Assert.True(excluded[noRole.EntryId]);
        Assert.True(excluded[noRate.EntryId]);
        Assert.True(excluded[noType.EntryId]);
        Assert.False(excluded[kept.EntryId]);
        Assert.Equal(95_000m, draft.Amounts.Base);
    }

    [Fact]
    public void ALineSaysWhereItsRateComesFrom()
    {
        var rates = new ProjectMemberRates(
            new ProjectRateCard(
                [ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 80_000m)), "COP", false, 1, DateTimeOffset.UtcNow)],
                new Dictionary<Guid, decimal>(),
                "COP",
                "COP"),
            new Dictionary<Guid, Guid> { [Walter] = Developer });

        var quoted = Assert.Single(Compute([Hour(60)]).Lines);
        var settings = Assert.Single(ChargeDraftCalculator.Compute([Hour(60)], new HashSet<Guid>(), rates, ServiceTypes, true, PeriodFrom, [], 0m).Lines);

        Assert.Equal((ProjectRateSource.Quoted, 95_000m, "Desarrollo"), (quoted.RateSource, quoted.HourlyRate, quoted.RoleName));
        Assert.Equal((ProjectRateSource.Settings, 80_000m), (settings.RateSource, settings.HourlyRate));
    }

    [Fact]
    public void AnEntryBeforeThePeriodIsLate()
    {
        var early = Hour(60, date: PeriodFrom.AddDays(-1));
        var first = Hour(60, date: PeriodFrom);

        var lines = Compute([early, first]).Lines.ToDictionary(line => line.Hour.EntryId, line => line.Late);

        Assert.True(lines[early.EntryId]);
        Assert.False(lines[first.EntryId]);
    }

    [Fact]
    public void APhaseOverItsEstimateSaysSo()
    {
        var hours = new[] { Hour(90, epic: Discovery), Hour(20, epic: Discovery) };

        var within = Assert.Single(Compute(hours, true, new ChargePhaseInput(Discovery, "Descubrimiento", 950_000m, 0m)).Phases);
        var over = Assert.Single(Compute(hours, true, new ChargePhaseInput(Discovery, "Descubrimiento", 950_000m, 900_000m)).Phases);
        var unknown = Assert.Single(Compute(hours, true, new ChargePhaseInput(Discovery, "Descubrimiento", null, 900_000m)).Phases);

        Assert.Equal((174_166.67m, 18.33m, false), (within.ThisCharge, within.Percent!.Value, within.OverEstimate));
        Assert.Equal((113.07m, true), (over.Percent!.Value, over.OverEstimate));
        Assert.Null(unknown.Percent);
        Assert.False(unknown.OverEstimate);
    }

    [Fact]
    public void TheHoursWithoutAPhaseGoInTheirOwnRowOnlyWhenThereIsSomethingToShow()
    {
        var empty = new ChargePhaseInput(Discovery, "Descubrimiento", 100m, 0m);
        var loose = new ChargePhaseInput(null, null, null, 0m);

        var without = Compute([Hour(60, epic: Discovery)], true, empty, loose);
        var with = Compute([Hour(60)], true, empty);

        Assert.Equal([(Guid?)Discovery], without.Phases.Select(phase => phase.EpicId));
        Assert.Equal([Discovery, null], with.Phases.Select(phase => phase.EpicId));
        Assert.Equal(95_000m, with.Phases[1].ThisCharge);
        Assert.Equal(0m, with.Phases[0].ThisCharge);
    }
}
