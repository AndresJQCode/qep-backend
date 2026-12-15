using System.Text.RegularExpressions;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using Modules.Payroll.UnitTests.Engine;

namespace Modules.Payroll.UnitTests;

/// <summary>La huella del <see cref="EngineInput"/> (R-16): decide si Hr, las capturas o la configuración cambiaron después de liquidar.</summary>
public sealed class InputFingerprintTests
{
    private static readonly DateOnly Day = new(2026, 11, 10);

    [Fact]
    public void TheSameInputHasTheSameFingerprint()
    {
        var first = InputFingerprint.Of(EngineTestData.Input(Day));
        var second = InputFingerprint.Of(EngineTestData.Input(Day));

        Assert.Equal(first, second);
        Assert.Matches(new Regex("^[0-9a-f]{64}$"), first);
    }

    // Review focus 1: the fingerprint saved by every period liquidated before vacations existed must still match, or all of them
    // would light up «sourceChanged». The literal was taken from the code before EngineInput gained Vacations.
    [Fact]
    public void NoVacationsKeepsTodaysFingerprint()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 11, 1), 2_500_000m);

        Assert.Empty(input.Vacations);
        Assert.Equal("125cf020cd4c40255e43dd04984d08a9dc7c1f2eb8884a6f0dc46c5738d258d4", InputFingerprint.Of(input));
    }

    // The same trap as the vacations, for the occasional mark: both literals were taken from the code before IncomeInput gained
    // Occasional and MonthAccumulators gained OccasionalIncome. A liquidated period must not turn «sourceChanged» at deploy time.
    [Fact]
    public void AnUnmarkedIncomeKeepsTodaysFingerprint()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 11, 1), 2_500_000m) with
        {
            Incomes =
            [
                EngineTestData.Income(SystemConceptKey.Commissions, 500_000m, true),
                EngineTestData.Income(SystemConceptKey.OtherIncome, 300_000.50m, false),
            ],
        };

        Assert.Equal("39e8788499a961e750a1264aa02645d412db77e878c5ba308381e9e9e60740a1", InputFingerprint.Of(input));
    }

    [Fact]
    public void ASecondHalfWithAPriorKeepsTodaysFingerprint()
    {
        var first = PayrollEngine.Liquidate(EngineTestData.Input(new DateOnly(2026, 11, 1), 2_500_000m) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 300_000m, false)],
        });
        var input = EngineTestData.Input(new DateOnly(2026, 11, 16), 2_500_000m) with { Prior = first.Month };

        Assert.Equal(300_000m, input.Prior.NonSalaryIncome);
        Assert.Equal("f68ffce65e122351e6b277b12cff585b0e880784e8deb75b977079be0acccf52", InputFingerprint.Of(input));
    }

    // R-2 (spec 2026-12-03): what the first half paid by absence is part of the prior, but a month without absences hashes as before the
    // field existed, whether it was saved without it, with null or with an empty list.
    [Fact]
    public void AMonthWithoutAbsencesKeepsItsFingerprintAndOneWithThemChangesIt()
    {
        var first = PayrollEngine.Liquidate(EngineTestData.Input(new DateOnly(2026, 11, 1), 2_500_000m));
        var input = EngineTestData.Input(new DateOnly(2026, 11, 16), 2_500_000m) with { Prior = first.Month };
        var json = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(first.Month, PayrollJson.Options))!.AsObject();
        Assert.True(json.Remove("absences"));
        var old = System.Text.Json.JsonSerializer.Deserialize<MonthAccumulators>(json.ToJsonString(), PayrollJson.Options)!;

        Assert.Null(first.Month.Absences);
        Assert.Equal(first.Month, old);
        Assert.Equal(InputFingerprint.Of(input), InputFingerprint.Of(input with { Prior = old with { Absences = [] } }));
        Assert.NotEqual(
            InputFingerprint.Of(input),
            InputFingerprint.Of(input with { Prior = old with { Absences = [new MonthAbsence(Guid.Empty, 333_350m, 333_350m)] } }));
    }

    // The catalog of the system concepts does not enter the fingerprint (spec «catálogo de conceptos»): an employee with own homonyms of
    // «Celular» and «Primas extralegales» keeps the fingerprint that the code gave before the 31 new concepts. The input names no
    // system concept, so the literal does not depend on the catalog.
    [Fact]
    public void AnEmployeeWithOwnHomonymsKeepsTodaysFingerprint()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 11, 1), 2_500_000m) with
        {
            Incomes = [new IncomeInput(Guid.Parse("0190aaaa-0000-7000-8000-000000000001"), "Primas extralegales", 400_000m, true)],
            Deductions = [new DeductionInput(Guid.Parse("0190aaaa-0000-7000-8000-000000000002"), "Celular", 35_000m)],
        };

        Assert.Equal("f3ea57eb543ff54f6822444c0837cadaf6503c5cf4d807421eb37010ec382748", InputFingerprint.Of(input));
    }

    // Spec 2026-12-03: without compensated vacations, the empty list and a prior in 0 hash as before 2026.12.4 (same literal as above).
    [Fact]
    public void WithoutCompensatedHashesAsBefore()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 11, 1), 2_500_000m);

        Assert.Empty(input.CompensatedVacations);
        Assert.Equal("125cf020cd4c40255e43dd04984d08a9dc7c1f2eb8884a6f0dc46c5738d258d4", InputFingerprint.Of(input));
        Assert.Equal(
            InputFingerprint.Of(input),
            InputFingerprint.Of(input with { Prior = input.Prior with { CompensatedVacationPay = 0m } }));
    }

    [Fact]
    public void ACompensatedVacationOrItsMonthChangesIt()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 12, 1), 3_000_000m);

        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(CompensatedVacationRuleTests.WithCompensated(input)));
        Assert.NotEqual(
            InputFingerprint.Of(input),
            InputFingerprint.Of(input with { Prior = input.Prior with { CompensatedVacationPay = 750_000m } }));
    }

    private static readonly Guid AbsenceId = Guid.Parse("0190aaaa-0000-7000-8000-00000000000a");

    private static EngineInput WithOneAbsence() => EngineTestData.Input(new DateOnly(2026, 11, 1), 3_000_000m) with
    {
        Absences = [EngineTestData.Absence("2026-11-06", "2026-11-15") with { AbsenceId = AbsenceId }],
    };

    // The same trap as the vacations, for the top-up (spec 2026-12-13): the literal was taken from the code before AbsenceInput gained
    // TopUp. With the setting off, a liquidated period with an absence must not turn «sourceChanged» at deploy time.
    [Fact]
    public void AnAbsenceWithoutTopUpKeepsTodaysFingerprint() =>
        Assert.Equal("da09e4a2fc71fbd642a8a62e219d1c6504a329b57c8d337ee53bf9889850ec52", InputFingerprint.Of(WithOneAbsence()));

    [Fact]
    public void TheTopUpChangesIt()
    {
        var input = WithOneAbsence();
        var toppedUp = input with { Absences = [input.Absences[0] with { TopUp = GeneralIllnessTopUp.FirstTwoDays }] };

        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(toppedUp));
    }

    [Fact]
    public void APriorAbsenceWithoutTopUpKeepsTodaysFingerprint()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 11, 16), 3_000_000m) with
        {
            Prior = MonthAccumulators.Empty with { Absences = [new MonthAbsence(AbsenceId, 66_670m, 66_670m)] },
        };

        Assert.Equal("8268102125f8024d5febaedc8662ecae1683ea0123c44cd6db5cd636b5a6eea9", InputFingerprint.Of(input));
        Assert.NotEqual(
            InputFingerprint.Of(input),
            InputFingerprint.Of(input with { Prior = input.Prior with { Absences = [input.Prior.Absences![0] with { TopUp = 33_330m }] } }));
    }

    [Fact]
    public void TheOccasionalMarkChangesIt()
    {
        var input = EngineTestData.Input(Day) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 100_000m, false)],
        };
        var occasional = input with { Incomes = [input.Incomes[0] with { Occasional = true }] };
        var secondHalf = EngineTestData.Input(new DateOnly(2026, 11, 16));
        var withOccasionalBefore = secondHalf with { Prior = secondHalf.Prior with { OccasionalIncome = 100_000m } };

        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(occasional));
        Assert.NotEqual(InputFingerprint.Of(secondHalf), InputFingerprint.Of(withOccasionalBefore));
    }

    [Fact]
    public void AVacationChangesIt()
    {
        var input = EngineTestData.Input(Day);
        var withVacation = input with
        {
            Vacations = [EngineTestData.Vacation(new DateOnly(2026, 11, 12), new DateOnly(2026, 11, 20), paidHere: true)],
        };

        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(withVacation));
    }

    [Fact]
    public void TheLegalSnapshotDoesNotChangeIt()
    {
        var input = EngineTestData.Input(Day);
        var other = input with { Legal = EngineTestData.ForDate(new DateOnly(2026, 8, 1)) };

        Assert.Equal(InputFingerprint.Of(input), InputFingerprint.Of(other));
    }

    [Fact]
    public void ASalaryChangeChangesIt()
    {
        var input = EngineTestData.Input(Day);
        var raised = input with
        {
            Salaries = [new SalarySegmentSource(new DateOnly(2025, 1, 1), 2_000_000m, false)],
        };

        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(raised));
    }

    [Fact]
    public void ACaptureOrASettingChangesIt()
    {
        var input = EngineTestData.Input(Day);

        var captured = input with { Overtime = [EngineTestData.Overtime(Modules.Payroll.Domain.SystemConceptKey.ExtraDay, 2m)] };
        var settings = input with { Settings = input.Settings with { Exonerated = false } };

        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(captured));
        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(settings));
    }

    [Fact]
    public void ATrailingZeroInADecimalDoesNotChangeIt()
    {
        var input = EngineTestData.Input(Day);
        var scaled = input with { Salaries = [new SalarySegmentSource(new DateOnly(2025, 1, 1), 1_750_905.00m, false)] };

        Assert.Equal(InputFingerprint.Of(input), InputFingerprint.Of(scaled));
    }

    // Decision 4: a name is a label, not an input. Renaming a concept or a workplace never makes a period «sourceChanged».
    [Fact]
    public void RenamingAConceptOrAWorkplaceDoesNotChangeIt()
    {
        var conceptId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
        var recurringId = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
        EngineInput With(string concept, string workplace) => EngineTestData.Input(Day) with
        {
            Workplace = new WorkplaceInfo(workplace, ArlClass.I, HighRiskPension: false),
            Overtime = [new OvertimeInput(conceptId, concept, 2m, null, 1.4m)],
            Incomes = [new IncomeInput(conceptId, concept, 100_000m, true)],
            Deductions = [new DeductionInput(conceptId, concept, 20_000m)],
            Recurring = [new RecurringInput(recurringId, concept, ConceptKind.Income, RecurringMode.Fixed, 50_000m, false, null)],
        };

        Assert.Equal(InputFingerprint.Of(With("Bono", "Sede principal")), InputFingerprint.Of(With("Bono de ventas", "Bodega norte")));
    }

    // Characterization: the nature of a concept still counts.
    [Fact]
    public void TheNatureOfAConceptStillChangesIt()
    {
        var input = EngineTestData.Input(Day) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 100_000m, true)],
        };
        var notSalary = input with { Incomes = [input.Incomes[0] with { SalaryConstitutive = false }] };
        var otherConcept = input with { Incomes = [input.Incomes[0] with { ConceptId = Guid.NewGuid() }] };

        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(notSalary));
        Assert.NotEqual(InputFingerprint.Of(input), InputFingerprint.Of(otherConcept));
    }

    [Fact]
    public void ThePeriodFingerprintIgnoresOrder()
    {
        var a = Guid.Parse("00000000-0000-0000-0000-00000000000a");
        var b = Guid.Parse("00000000-0000-0000-0000-00000000000b");
        var c = Guid.Parse("00000000-0000-0000-0000-00000000000c");

        var one = InputFingerprint.OfPeriod([(a, "fa"), (b, "fb")], [(c, "SalaryBelowMinimum")]);
        var two = InputFingerprint.OfPeriod([(b, "fb"), (a, "fa")], [(c, "SalaryBelowMinimum")]);

        Assert.Equal(one, two);
        Assert.NotEqual(one, InputFingerprint.OfPeriod([(a, "fa"), (b, "fX")], [(c, "SalaryBelowMinimum")]));
        Assert.NotEqual(one, InputFingerprint.OfPeriod([(a, "fa"), (b, "fb")], [(c, "MissingWorkplace")]));
        Assert.NotEqual(one, InputFingerprint.OfPeriod([(a, "fa"), (b, "fb")], []));
    }
}
