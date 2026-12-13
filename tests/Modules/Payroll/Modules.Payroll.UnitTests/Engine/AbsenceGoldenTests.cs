using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using static Modules.Payroll.UnitTests.Engine.EngineTestData;

namespace Modules.Payroll.UnitTests.Engine;

/// <summary>
/// Casos de oro de ausencias (spec 2026-12-03, «Cálculo» y «Preguntas y respuesta propuesta»), con la aritmética hecha a mano en cada
/// comentario. Datos ficticios: SMMLV 2026 de 1.750.905 y mes de 30 días. Los tipos abiertos son <c>GeneralIllness</c> hasta el día
/// 180, <c>WorkAccident</c> y <c>PaidLeave</c>.
/// </summary>
public sealed class AbsenceGoldenTests
{
    private const decimal Salary = 3_000_000m;

    private static DateOnly D(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd");

    private static EngineInput With(EngineInput input, params AbsenceInput[] absences) => input with { Absences = absences };

    private static EmployeeLiquidation Run(string periodDay, decimal salary, params AbsenceInput[] absences) =>
        PayrollEngine.Liquidate(With(Input(D(periodDay), salary), absences));

    /// <summary>Las dos quincenas del mes, la segunda con los acumulados de la primera.</summary>
    private static (EmployeeLiquidation First, EmployeeLiquidation Second) Month(
        string firstDay, string secondDay, Func<EngineInput, EngineInput> change, params AbsenceInput[] absences)
    {
        var first = PayrollEngine.Liquidate(change(With(Input(D(firstDay), Salary), absences)));
        var second = PayrollEngine.Liquidate(change(With(Input(D(secondDay), Salary), absences)) with { Prior = first.Month });
        return (first, second);
    }

    private static decimal Amount(EmployeeLiquidation result, string code) => result.Lines.Where(line => line.Code == code).Sum(line => line.Amount);

    private static PayrollLine AbsenceLine(EmployeeLiquidation result) =>
        Assert.Single(result.Lines, line => line.Code.StartsWith("absence:", StringComparison.Ordinal));

    private static object? Traced(PayrollLine line, string name) => line.Trace.Inputs.SingleOrDefault(input => input.Name == name)?.Value;

    // El ejemplo del spec: salario e IBC anterior 3.000.000, incapacidad común del 6 al 15 de noviembre (10 días).
    //   Día = 3.000.000 × 0,6667 ÷ 30 = 66.670. Días 1-2 (empresa) = 133.340; 3-10 (EPS) = 533.360; total 666.700.
    //   Salario = 5 + 15 = 20 días = 2.000.000. IBC = 2.000.000 + 666.700 = 2.666.700; salud y pensión = 106.668 cada una.
    //   Auxilio = 249.095 × 20 ÷ 30 = 166.063,33 → 166.063. ARL sobre 2.000.000 = 10.440 → 10.500. Caja = 80.000.
    //   C-8: provisiones de vacaciones sobre 2.000.000 + 1.000.000 (10 días a salario vigente) = 3.000.000 × 0,0417 = 125.100.
    [Fact]
    public void TheExampleOfTheSpec()
    {
        var (first, second) = Month("2026-11-01", "2026-11-16", input => input, Absence("2026-11-06", "2026-11-15"));

        Assert.Equal((5, 10, 0), (first.WorkedDays, first.AbsenceDays, first.VacationDays));
        Assert.Equal((15, 0), (second.WorkedDays, second.AbsenceDays));
        var line = AbsenceLine(first);
        Assert.Equal(666_700m, line.Amount);
        Assert.Equal(PayrollLineGroup.Earning, line.Group);
        Assert.Null(line.SalaryConstitutive);
        Assert.Equal(666_700m, first.Summary.AbsencePay);
        Assert.Equal(0m, second.Summary.AbsencePay);
        Assert.DoesNotContain(second.Lines, item => item.Code.StartsWith("absence:", StringComparison.Ordinal));
        Assert.Equal(2_000_000m, first.Summary.Salary + second.Summary.Salary);
        Assert.Equal(1_166_700m, Amount(first, "ibc"));
        Assert.Equal(2_666_700m, Amount(second, "ibc"));
        Assert.Equal((46_668m, 60_000m), (first.Summary.HealthEmployee, second.Summary.HealthEmployee));
        Assert.Equal(106_668m, first.Summary.PensionEmployee + second.Summary.PensionEmployee);
        Assert.Equal(166_063m, first.Summary.TransportAllowance + second.Summary.TransportAllowance);
        Assert.Equal(10_500m, first.Summary.Arl + second.Summary.Arl);
        Assert.Equal(80_000m, first.Summary.CompensationFund + second.Summary.CompensationFund);
        Assert.Equal(125_100m, first.Summary.Vacation + second.Summary.Vacation);

        // Devengado = salario + ausencia + auxilio, y el neto lo lleva.
        Assert.Equal(500_000m + 666_700m + 41_516m, first.Summary.TotalEarned);
        Assert.Equal(first.Summary.TotalEarned - first.Summary.TotalDeductions, first.Summary.Net);
    }

    // C-8 en las otras provisiones, primera quincena del ejemplo: base = 500.000 + 41.516 de auxilio + 10 días a 100.000 = 1.541.516.
    //   Cesantías y prima = × 0,0833 = 128.408,28 → 128.408; intereses = × 0,01 = 15.415,16 → 15.415. Nunca entra el auxilio de
    //   incapacidad (666.700).
    [Fact]
    public void TheProvisionsUseTheSalaryInForceAndNotTheSubsidy()
    {
        var result = Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-15"));

        Assert.Equal(128_408m, result.Summary.Severance);
        Assert.Equal(128_408m, result.Summary.Premium);
        Assert.Equal(15_415m, result.Summary.SeveranceInterest);
        Assert.Equal(62_550m, result.Summary.Vacation);
        Assert.Equal(
            1_000_000m, Traced(result.Lines.Single(line => line.Code == "severance"), "Días de ausencia como tiempo de servicio"));
    }

    // El rastro (spec «Líneas» y C-10): fechas, ordinal, días y valor por pagador, base y fuente, y la norma.
    [Fact]
    public void TheLineTracesDatesOrdinalPayersBaseAndBasis()
    {
        var line = AbsenceLine(Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-15")));

        Assert.Equal(D("2026-11-06"), Traced(line, "Inicio"));
        Assert.Equal(D("2026-11-15"), Traced(line, "Fin"));
        Assert.Equal(1, Traced(line, "Día de ausencia en que empieza"));
        Assert.Equal(10, Traced(line, "Días de ausencia"));
        Assert.Equal(2, Traced(line, "Días a cargo de la empresa"));
        Assert.Equal(133_340m, Traced(line, "Valor a cargo de la empresa"));
        Assert.Equal(8, Traced(line, "Días a cargo de la EPS"));
        Assert.Equal(533_360m, Traced(line, "Valor a cargo de la EPS"));
        Assert.Equal(3_000_000m, Traced(line, "IBC del mes anterior"));
        Assert.Equal(30, Traced(line, "Días cotizados del mes anterior"));
        Assert.Equal("IBC tecleado", Traced(line, "Fuente de la base"));
        Assert.Contains("CST art. 227", line.Trace.Note, StringComparison.Ordinal);
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "GeneralIllnessFirst90DaysRate");
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "Smmlv");
        Assert.DoesNotContain("Incapacidad", line.Label, StringComparison.OrdinalIgnoreCase);
    }

    // Sin IBC de QEP ni tecleado se usa el salario, con su nota en la línea y en el IBC.
    [Fact]
    public void TheSalaryAsTheBaseLeavesANote()
    {
        var result = Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-15") with { PreviousIbcSource = VacationIbcSource.Salary });

        Assert.Contains("se usa el salario", AbsenceLine(result).Trace.Note, StringComparison.Ordinal);
        Assert.Contains("se usa el salario", result.Lines.Single(line => line.Code == "ibc").Trace.Note, StringComparison.Ordinal);
    }

    // C-1: IBC anterior 3.600.000. Días 1-2 = 3.600.000 × 0,6667 × 2 ÷ 30 = 160.008; 3-10 = 640.032; total 800.040.
    [Fact]
    public void C1TheEmployerDaysUseThePreviousIbcToo()
    {
        var line = AbsenceLine(Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-15", ibc: 3_600_000m)));

        Assert.Equal(800_040m, line.Amount);
        Assert.Equal(160_008m, Traced(line, "Valor a cargo de la empresa"));
        Assert.Equal(640_032m, Traced(line, "Valor a cargo de la EPS"));
    }

    // C-1, salario mínimo: 1.750.905 × 0,6667 ÷ 30 = 38.910,94 queda bajo 1.750.905 ÷ 30 = 58.363,50; 10 días = 583.635.
    //   IBC del mes = 583.635 + 1.750.905 × 5 ÷ 30 (291.817,50 → línea 291.818) = 875.453.
    [Fact]
    public void C1TheMinimumWageIsPaidAtTheFloor()
    {
        var result = Run("2026-11-01", Smmlv, Absence("2026-11-06", "2026-11-15", ibc: Smmlv));

        Assert.Equal(583_635m, result.Summary.AbsencePay);
        Assert.Equal(291_818m, result.Summary.Salary);
        Assert.Equal(875_453m, Amount(result, "ibc"));
    }

    // C-3, prórroga: la segunda incapacidad va del 25 al 30 y son los días 11 a 16: 6 × 66.670 = 400.020, todos de la EPS.
    [Fact]
    public void C3AnExtensionHasNoEmployerDays()
    {
        var line = AbsenceLine(Run("2026-11-16", Salary, Absence("2026-11-25", "2026-11-30", firstDay: 11)));

        Assert.Equal(400_020m, line.Amount);
        Assert.Equal(11, Traced(line, "Día de ausencia en que empieza"));
        Assert.Equal(6, Traced(line, "Días a cargo de la EPS"));
        Assert.Null(Traced(line, "Días a cargo de la empresa"));
    }

    // C-3, días 91 a 100 con 3.000.000: 50.000 diarios, sube al piso de 58.363,50; 10 días = 583.635.
    [Fact]
    public void C3TheDaysFromNinetyOneAreHalfWithTheFloor()
    {
        var line = AbsenceLine(Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-15", firstDay: 91)));

        Assert.Equal(583_635m, line.Amount);
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "GeneralIllnessAfter90DaysRate");
        Assert.DoesNotContain(line.Trace.LegalValues, value => value.Key == "GeneralIllnessFirst90DaysRate");
    }

    // Corte 90/91 con IBC 6.000.000: el día 90 vale 6.000.000 × 0,6667 ÷ 30 = 133.340 y el 91, 6.000.000 × 0,5 ÷ 30 = 100.000.
    [Fact]
    public void DayNinetyAndDayNinetyOneHaveDifferentRates()
    {
        var line = AbsenceLine(Run("2026-11-01", 6_000_000m, Absence("2026-11-06", "2026-11-07", firstDay: 90, ibc: 6_000_000m)));

        Assert.Equal(233_340m, line.Amount);
    }

    // Corte 180/181 con IBC 6.000.000: el día 180 todavía vale 100.000; el 181 no se liquida (D-14): el empleado llega bloqueado y el
    // motor se niega a ponerle un valor.
    [Fact]
    public void DayOneHundredEightyOneIsNotLiquidated()
    {
        Assert.Equal(100_000m, Run("2026-11-01", 6_000_000m, Absence("2026-11-06", "2026-11-06", firstDay: 180, ibc: 6_000_000m)).Summary.AbsencePay);

        Assert.Throws<InvalidOperationException>(() =>
            Run("2026-11-01", 6_000_000m, Absence("2026-11-06", "2026-11-07", firstDay: 180, ibc: 6_000_000m)));
    }

    [Theory]
    [InlineData(AbsenceType.Maternity)]
    [InlineData(AbsenceType.Paternity)]
    [InlineData(AbsenceType.UnpaidLeave)]
    public void AClosedTypeNeverGetsAValue(AbsenceType type)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-07", type: type)));

        // The message reaches the logs: the type of an absence is health data.
        Assert.DoesNotContain(type.ToString(), exception.Message, StringComparison.Ordinal);
    }

    // C-4: licencia remunerada de 3 días, salario 3.000.000 e IBC anterior 3.300.000, empresa sin exoneración.
    //   Se pagan 3 × 100.000 = 300.000. Salario de 12 días = 1.200.000.
    //   IBC = 1.200.000 + 3.300.000 × 3 ÷ 30 (330.000) = 1.530.000; salud del trabajador = 61.200 (13.200 por los 3 días).
    //   ARL sin la licencia: 1.200.000 × 0,00522 = 6.264 → 6.300. Parafiscales sobre 1.200.000 + 300.000 = 1.500.000:
    //   caja 60.000, ICBF 45.000, SENA 30.000.
    [Fact]
    public void C4APaidLeave()
    {
        var input = Input(D("2026-11-01"), Salary);
        input = input with { Settings = input.Settings with { Exonerated = false } };

        var result = PayrollEngine.Liquidate(With(input, Absence("2026-11-03", "2026-11-05", type: AbsenceType.PaidLeave, ibc: 3_300_000m)));

        Assert.Equal((12, 3), (result.WorkedDays, result.AbsenceDays));
        Assert.Equal(300_000m, result.Summary.AbsencePay);
        Assert.Equal(1_200_000m, result.Summary.Salary);
        Assert.Equal(1_530_000m, Amount(result, "ibc"));
        Assert.Equal((61_200m, 61_200m), (result.Summary.HealthEmployee, result.Summary.PensionEmployee));
        Assert.Equal(6_300m, result.Summary.Arl);
        Assert.Equal((60_000m, 45_000m, 30_000m), (result.Summary.CompensationFund, result.Summary.Icbf, result.Summary.Sena));
        Assert.Equal(3, Traced(AbsenceLine(result), "Días a cargo de la empresa"));
    }

    // C-4, regla del 40 % con 900.000 no salariales: con la licencia el total es 1.200.000 + 900.000 + 300.000 = 2.400.000 y el tope
    //   960.000, así que no hay exceso: IBC = 1.200.000 + 330.000 = 1.530.000. Con 1.200.000 no salariales el total es 2.700.000, el
    //   tope 1.080.000 y el exceso 120.000: IBC = 1.200.000 + 120.000 + 330.000 = 1.650.000.
    [Theory]
    [InlineData(900_000, 1_530_000)]
    [InlineData(1_200_000, 1_650_000)]
    public void C4ThePaidLeaveAddsToTheTotalOfTheFortyPercent(int nonSalary, int ibc)
    {
        var input = Input(D("2026-11-01"), Salary) with { Incomes = [Income(SystemConceptKey.OtherIncome, nonSalary, false)] };

        var result = PayrollEngine.Liquidate(With(input, Absence("2026-11-03", "2026-11-05", type: AbsenceType.PaidLeave, ibc: 3_300_000m)));

        Assert.Equal(ibc, Amount(result, "ibc"));
    }

    // La incapacidad no suma al total del 40 %: 1.200.000 + 900.000 = 2.100.000, tope 840.000, exceso 60.000.
    //   IBC = 1.260.000 + 3 días × 66.670 (200.010) = 1.460.010.
    [Fact]
    public void TheGeneralIllnessDoesNotAddToTheTotalOfTheFortyPercent()
    {
        var input = Input(D("2026-11-01"), Salary) with { Incomes = [Income(SystemConceptKey.OtherIncome, 900_000m, false)] };

        var result = PayrollEngine.Liquidate(With(input, Absence("2026-11-03", "2026-11-05")));

        Assert.Equal(1_460_010m, Amount(result, "ibc"));
    }

    // C-6: accidente el lunes 7 de diciembre (salario normal) e incapacidad del 8 al 17: 8 días en la primera y 2 en la segunda, al
    //   100 % de 3.000.000 ÷ 30 = 800.000 + 200.000 = 1.000.000. Salario 20 días = 2.000.000; IBC = 3.000.000.
    //   Patronales sin exoneración: pensión 360.000 (240.000 + los 120.000 del accidente), salud 255.000 (170.000 + 85.000).
    //   Trabajador: 120.000 y 120.000 (40.000 y 40.000 por el accidente). ARL y parafiscales sólo sobre 2.000.000.
    [Fact]
    public void C6AWorkAccident()
    {
        var (first, second) = Month(
            "2026-12-01",
            "2026-12-16",
            input => input with { Settings = input.Settings with { Exonerated = false } },
            Absence("2026-12-08", "2026-12-17", type: AbsenceType.WorkAccident));

        Assert.Equal((7, 8), (first.WorkedDays, first.AbsenceDays));
        Assert.Equal((13, 2), (second.WorkedDays, second.AbsenceDays));
        Assert.Equal((800_000m, 200_000m), (first.Summary.AbsencePay, second.Summary.AbsencePay));
        Assert.Equal(2_000_000m, first.Summary.Salary + second.Summary.Salary);
        Assert.Equal(3_000_000m, Amount(second, "ibc"));
        Assert.Equal(120_000m, first.Summary.HealthEmployee + second.Summary.HealthEmployee);
        Assert.Equal(120_000m, first.Summary.PensionEmployee + second.Summary.PensionEmployee);
        Assert.Equal(360_000m, first.Summary.PensionEmployer + second.Summary.PensionEmployer);
        Assert.Equal(255_000m, first.Summary.HealthEmployer + second.Summary.HealthEmployer);
        Assert.Equal(10_500m, first.Summary.Arl + second.Summary.Arl);
        Assert.Equal(80_000m, first.Summary.CompensationFund + second.Summary.CompensationFund);
        Assert.Equal(60_000m, first.Summary.Icbf + second.Summary.Icbf);
        Assert.Equal(40_000m, first.Summary.Sena + second.Summary.Sena);
        Assert.Equal(8, Traced(AbsenceLine(first), "Días a cargo de la ARL"));
    }

    // Piso del accidente de trabajo (R-26): nunca menos de SMMLV ÷ 30 por día, como la incapacidad común.
    //   IBC anterior 1.200.000 (30 días), 10 días: 1.200.000 × 10 ÷ 30 = 400.000 < 1.750.905 × 10 ÷ 30 = 583.635 → paga el piso.
    [Fact]
    public void AWorkAccidentWithALowBaseIsPaidAtTheFloor()
    {
        var result = Run("2026-11-01", Salary, Absence("2026-11-02", "2026-11-11", type: AbsenceType.WorkAccident, ibc: 1_200_000m));

        var line = AbsenceLine(result);
        Assert.Equal(583_635m, line.Amount);
        Assert.Equal(583_635m, result.Summary.AbsencePay);
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "Smmlv");
    }

    // La base alta gana: 3.000.000 × 10 ÷ 30 = 1.000.000 > 583.635.
    [Fact]
    public void AWorkAccidentWithAHighBaseKeepsTheBase()
    {
        var result = Run("2026-11-01", Salary, Absence("2026-11-02", "2026-11-11", type: AbsenceType.WorkAccident, ibc: 3_000_000m));

        Assert.Equal(1_000_000m, AbsenceLine(result).Amount);
    }

    // C-9 y quincena entera ausente: del 16 al 31 de diciembre son 15 días (no 16): 15 × 66.670 = 1.000.050. Sin salario ni auxilio, y
    //   el neto no queda negativo: IBC del mes = 1.500.000 + 1.000.050 = 2.500.050; salud 100.002 − 60.000 = 40.002.
    [Fact]
    public void C9AWholeSecondHalfOfDecemberIsFifteenDays()
    {
        var (first, second) = Month("2026-12-01", "2026-12-16", input => input, Absence("2026-12-16", "2026-12-31"));

        Assert.Equal(0, first.AbsenceDays);
        Assert.Equal((0, 15), (second.WorkedDays, second.AbsenceDays));
        Assert.Equal((0m, 1_000_050m, 0m), (second.Summary.Salary, second.Summary.AbsencePay, second.Summary.TransportAllowance));
        Assert.Equal(2_500_050m, Amount(second, "ibc"));
        Assert.Equal(40_002m, second.Summary.HealthEmployee);
        Assert.Equal(1_000_050m - 80_004m, second.Summary.Net);
    }

    // C-9: del 25 al 28 de febrero son 4 días (no 6): 4 × 66.670 = 266.680, y 11 de salario = 1.100.000.
    [Fact]
    public void C9TheLastDaysOfFebruaryAreFour()
    {
        var result = Run("2027-02-16", Salary, Absence("2027-02-25", "2027-02-28"));

        Assert.Equal((11, 4), (result.WorkedDays, result.AbsenceDays));
        Assert.Equal((1_100_000m, 266_680m), (result.Summary.Salary, result.Summary.AbsencePay));
    }

    // Sólo el 31: 1 día de ausencia (66.670) y 14 de salario (1.400.000).
    [Fact]
    public void ALoneThirtyFirstTakesOneDay()
    {
        var result = Run("2026-12-16", Salary, Absence("2026-12-31", "2026-12-31"));

        Assert.Equal((14, 1), (result.WorkedDays, result.AbsenceDays));
        Assert.Equal((1_400_000m, 66_670m), (result.Summary.Salary, result.Summary.AbsencePay));
    }

    // Cruza de mes: del 25 de noviembre al 5 de diciembre. Noviembre paga 6 días (400.020: 133.340 de la empresa y 266.680 de la EPS).
    //   Diciembre recibe la ausencia recortada al 1.º con el ordinal 7: 5 × 66.670 = 333.350, todos de la EPS.
    [Fact]
    public void AnAbsenceThatCrossesTheMonthKeepsItsOrdinal()
    {
        var november = Run("2026-11-16", Salary, Absence("2026-11-25", "2026-11-30"));
        var december = Run("2026-12-01", Salary, Absence("2026-12-01", "2026-12-05", firstDay: 7));

        Assert.Equal(400_020m, november.Summary.AbsencePay);
        Assert.Equal(133_340m, Traced(AbsenceLine(november), "Valor a cargo de la empresa"));
        Assert.Equal(333_350m, december.Summary.AbsencePay);
        Assert.Null(Traced(AbsenceLine(december), "Días a cargo de la empresa"));
    }

    // Aumento de 3.000.000 a 3.600.000 el 10 de noviembre y licencia del 8 al 12: 2 × 100.000 + 3 × 120.000 = 560.000.
    //   Salario: del 1 al 7, 7 × 100.000; del 13 al 15, 3 × 120.000 = 1.060.000.
    //   La incapacidad de las mismas fechas no se mueve con el aumento: 5 × 66.670 = 333.350.
    [Fact]
    public void ARaiseInTheMiddleOnlyMovesThePaidLeave()
    {
        SalarySegmentSource[] salaries =
        [
            new(new DateOnly(2025, 1, 1), 3_000_000m, false),
            new(new DateOnly(2026, 11, 10), 3_600_000m, false),
        ];
        var input = Input(D("2026-11-01"), Salary) with { Salaries = salaries };

        var leave = PayrollEngine.Liquidate(With(input, Absence("2026-11-08", "2026-11-12", type: AbsenceType.PaidLeave)));
        var illness = PayrollEngine.Liquidate(With(input, Absence("2026-11-08", "2026-11-12")));

        Assert.Equal((1_060_000m, 560_000m), (leave.Summary.Salary, leave.Summary.AbsencePay));
        Assert.Equal((1_060_000m, 333_350m), (illness.Summary.Salary, illness.Summary.AbsencePay));

        // Las provisiones de las dos: 1.060.000 + 560.000 a salario vigente = 1.620.000 × 0,0417 = 67.554.
        Assert.Equal((67_554m, 67_554m), (leave.Summary.Vacation, illness.Summary.Vacation));
    }

    // Vacaciones del 1 al 5 de diciembre (500.000), incapacidad del 6 al 10 (333.350) y 5 días trabajados (500.000).
    //   IBC = 500.000 + 3.000.000 × 5 ÷ 30 (500.000) + 333.350 = 1.333.350. ARL sobre 500.000 = 2.610 → 2.700.
    //   Caja sobre 500.000 + 500.000 de vacaciones = 40.000.
    [Fact]
    public void VacationsAndAnAbsenceInTheSameQuincena()
    {
        var input = Input(D("2026-12-01"), Salary) with { Vacations = [Vacation(D("2026-12-01"), D("2026-12-05"), paidHere: true)] };

        var result = PayrollEngine.Liquidate(With(input, Absence("2026-12-06", "2026-12-10")));

        Assert.Equal((5, 5, 5), (result.WorkedDays, result.VacationDays, result.AbsenceDays));
        Assert.Equal((500_000m, 500_000m, 333_350m), (result.Summary.Salary, result.Summary.VacationPay, result.Summary.AbsencePay));
        Assert.Equal(1_333_350m, Amount(result, "ibc"));
        Assert.Equal((2_700m, 40_000m), (result.Summary.Arl, result.Summary.CompensationFund));
    }

    // Contrato que empieza el 6 de noviembre: cubre 10 días; incapacidad del 10 al 15 = 6 (400.020) y 4 de salario (400.000).
    [Fact]
    public void APartialContractOnlyCountsTheDaysItCovers()
    {
        var input = Input(D("2026-11-01"), Salary) with
        {
            ContractStart = D("2026-11-06"),
            Salaries = [new SalarySegmentSource(D("2026-11-06"), Salary, false)],
        };

        var result = PayrollEngine.Liquidate(With(input, Absence("2026-11-10", "2026-11-15")));

        Assert.Equal((4, 6), (result.WorkedDays, result.AbsenceDays));
        Assert.Equal((400_000m, 400_020m), (result.Summary.Salary, result.Summary.AbsencePay));
    }

    // Mes anterior parcial: 1.500.000 de 15 días cotizados son 100.000 diarios. 10 días × 100.000 × 0,6667 = 666.700, y la licencia
    //   aporta 100.000 por día al IBC.
    [Fact]
    public void APartialPreviousMonthIsDividedByItsDays()
    {
        var illness = Absence("2026-11-06", "2026-11-15", ibc: 1_500_000m) with { PreviousMonthDays = 15 };
        var leave = illness with { Type = AbsenceType.PaidLeave };

        Assert.Equal(666_700m, Run("2026-11-01", Salary, illness).Summary.AbsencePay);
        Assert.Equal(1_500_000m, Amount(Run("2026-11-01", Salary, leave), "ibc"));
    }

    // Concepto proporcional de 150.000 con 5 días trabajados: 150.000 × 5 ÷ 15 = 50.000. El fijo de 80.000 no cambia.
    [Fact]
    public void AProportionalConceptFollowsTheWorkedDays()
    {
        var proportional = new RecurringInput(
            Guid.NewGuid(), "Bono", ConceptKind.Income, RecurringMode.Proportional, 150_000m, true, null);
        var fixedOne = new RecurringInput(Guid.NewGuid(), "Cuota", ConceptKind.Deduction, RecurringMode.Fixed, 80_000m, false, null);
        var input = Input(D("2026-11-01"), Salary) with { Recurring = [proportional, fixedOne] };

        var result = PayrollEngine.Liquidate(With(input, Absence("2026-11-06", "2026-11-15")));

        Assert.Equal((50_000m, 80_000m), (result.Summary.OtherSalaryIncome, result.Summary.OtherDeductions));
    }

    // El mes cierra exacto: 15 y 16 de noviembre al piso son 2 × 58.363,50 = 116.727. La primera paga 58.364 y la segunda 58.363.
    [Fact]
    public void TheMonthClosesExactlyWhenEachHalfHasHalfAPeso()
    {
        var (first, second) = Month("2026-11-01", "2026-11-16", input => input, Absence("2026-11-15", "2026-11-16", ibc: Smmlv));

        Assert.Equal((58_364m, 58_363m), (first.Summary.AbsencePay, second.Summary.AbsencePay));
    }

    /// <summary>
    /// Las dos quincenas de noviembre cuando la base cambia entre ellas: la primera se liquidó con <paramref name="firstIbc"/> y la
    /// segunda lee <paramref name="secondIbc"/> (se reabrió el mes anterior o se corrigió el IBC tecleado).
    /// </summary>
    private static (EmployeeLiquidation First, EmployeeLiquidation Second) MonthWithANewBase(
        AbsenceInput absence, decimal firstIbc, decimal secondIbc)
    {
        var first = Run("2026-11-01", Salary, absence with { PreviousMonthIbc = firstIbc });
        var second = PayrollEngine.Liquidate(
            With(Input(D("2026-11-16"), Salary), absence with { PreviousMonthIbc = secondIbc }) with { Prior = first.Month });
        return (first, second);
    }

    // R-2: incapacidad del 11 al 20, salario 3.000.000 (20 días trabajados = 2.000.000).
    //   Día a 3.000.000 = 66.670 y a 3.600.000 = 80.004. De 3,0 a 3,6: la primera pagó 5 × 66.670 = 333.350 y el mes vale 800.040, así
    //   que la segunda paga 466.690. Al revés: 400.020 pagados, mes 666.700, segunda 266.680.
    //   El IBC del mes lleva lo pagado en el mes, ni un peso más: 2.800.040 y 2.666.700.
    [Theory]
    [InlineData(3_000_000, 3_600_000, 333_350, 466_690, 2_800_040)]
    [InlineData(3_600_000, 3_000_000, 400_020, 266_680, 2_666_700)]
    public void R2TheSecondHalfAdjustsWhatTheFirstOnePaidWithAnotherBase(
        int firstIbc, int secondIbc, int firstPay, int secondPay, int ibc)
    {
        var (first, second) = MonthWithANewBase(Absence("2026-11-11", "2026-11-20"), firstIbc, secondIbc);

        Assert.Equal((firstPay, secondPay), (first.Summary.AbsencePay, second.Summary.AbsencePay));
        Assert.Equal(ibc, Amount(second, "ibc"));
        Assert.Equal(first.Summary.AbsencePay, Traced(AbsenceLine(second), "Pagado en la primera quincena"));
        // The five days of the first half with the new base, less what they were paid: ±66,670.
        Assert.Equal(secondPay - firstPay, 2 * (decimal)Traced(AbsenceLine(second), "Ajuste de la primera quincena")!);
    }

    // R-2, sin línea negativa: del 11 al 16 con 4.500.000 la primera pagó 5 × 100.005 = 500.025. Con 3.000.000 el mes vale
    //   6 × 66.670 = 400.020, menos de lo pagado: la segunda paga 0 y el mes y el IBC se quedan en los 500.025 pagados.
    //   Trabajó 10 + 14 = 24 días: IBC = 2.400.000 + 500.025.
    [Fact]
    public void R2TheAdjustmentNeverTakesMoneyBack()
    {
        var (_, second) = MonthWithANewBase(Absence("2026-11-11", "2026-11-16"), 4_500_000m, 3_000_000m);

        Assert.Equal(0m, second.Summary.AbsencePay);
        Assert.Equal(2_900_025m, Amount(second, "ibc"));
    }

    // R-2: una ausencia que termina en la primera quincena no tiene línea en la segunda. No hay dónde ajustar: el IBC lleva lo que se
    //   pagó (333.350) aunque la base nueva valga 400.020. IBC = 2.500.000 + 333.350.
    [Fact]
    public void R2AnAbsenceOfTheFirstHalfKeepsWhatItPaid()
    {
        var (_, second) = MonthWithANewBase(Absence("2026-11-11", "2026-11-15"), 3_000_000m, 3_600_000m);

        Assert.Equal(0m, second.Summary.AbsencePay);
        Assert.Equal(2_833_350m, Amount(second, "ibc"));
    }

    // R-2, licencia remunerada: se paga a salario (10 × 100.000 = 1.000.000) y sólo su IBC mira la base. Del 11 al 20 con la base nueva,
    //   3.600.000 × 10 ÷ 30 = 1.200.000: IBC = 3.200.000. Si termina el 15 conserva la parte guardada, 3.000.000 × 5 ÷ 30 = 500.000:
    //   IBC = 2.500.000 + 500.000.
    [Theory]
    [InlineData("2026-11-20", 500_000, 3_200_000)]
    [InlineData("2026-11-15", 0, 3_000_000)]
    public void R2APaidLeaveAdjustsOnlyItsIbc(string end, int secondPay, int ibc)
    {
        var (_, second) = MonthWithANewBase(Absence("2026-11-11", end, type: AbsenceType.PaidLeave), 3_000_000m, 3_600_000m);

        Assert.Equal(secondPay, second.Summary.AbsencePay);
        Assert.Equal(ibc, Amount(second, "ibc"));
    }

    private const GeneralIllnessTopUp Top = GeneralIllnessTopUp.FirstTwoDays;

    private static List<PayrollLine> TopUpLines(EmployeeLiquidation result) =>
        result.Lines.Where(line => line.Code.StartsWith("absence_complement:", StringComparison.Ordinal)).ToList();

    // Complemento (spec 2026-12-13), el ejemplo de la tarjeta: legal de los días 1-2 = 3.000.000 × 0,6667 × 2 ÷ 30 = 133.340;
    //   salario de esos días = 3.000.000 × 2 ÷ 30 = 200.000; complemento = 200.000 − 133.340 = 66.660. Ausencias = 666.700 + 66.660.
    [Fact]
    public void TheTopUpCompletesDaysOneAndTwoOfTheExample()
    {
        var absence = Absence("2026-11-06", "2026-11-15", topUp: Top);

        var result = Run("2026-11-01", Salary, absence);

        Assert.Equal(666_700m, AbsenceLine(result).Amount);
        var line = Assert.Single(TopUpLines(result));
        Assert.Equal($"absence_complement:{absence.AbsenceId}", line.Code);
        Assert.Equal(66_660m, line.Amount);
        Assert.Equal(PayrollLineGroup.Earning, line.Group);
        Assert.Equal("Complemento de ausencia", line.Label);
        Assert.Null(line.SalaryConstitutive);
        Assert.DoesNotContain("Incapacidad", line.Label, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, Traced(line, "Días completados"));
        Assert.Equal(200_000m, Traced(line, "Salario de esos días"));
        Assert.Equal(133_340m, Traced(line, "Valor legal de esos días"));
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "GeneralIllnessFirst90DaysRate");
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "Smmlv");
        Assert.Equal(733_360m, result.Summary.AbsencePay);
        Assert.Equal(500_000m + 666_700m + 66_660m + 41_516m, result.Summary.TotalEarned);
    }

    // Con el ajuste apagado todo es como antes: sin línea, 666.700 de ausencia e IBC de 500.000 + 666.700.
    [Fact]
    public void WithoutTheTopUpThereIsNoComplementLine()
    {
        var result = Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-15"));

        Assert.Empty(TopUpLines(result));
        Assert.Equal(666_700m, result.Summary.AbsencePay);
        Assert.Equal(1_166_700m, Amount(result, "ibc"));
    }

    // IBC de la primera = 500.000 + 666.700 + 66.660 = 1.233.360; del mes = 2.000.000 + 666.700 + 66.660 = 2.733.360. Salud 4 % =
    //   109.334,4: 49.334 en la primera y 60.000 en la segunda; pensión igual. ARL, caja y provisiones, como sin el ajuste.
    [Fact]
    public void TheTopUpEntersHealthAndPensionButNotArlNorParafiscals()
    {
        var (first, second) = Month("2026-11-01", "2026-11-16", input => input, Absence("2026-11-06", "2026-11-15", topUp: Top));

        Assert.Equal(1_233_360m, Amount(first, "ibc"));
        Assert.Equal(2_733_360m, Amount(second, "ibc"));
        Assert.Equal((49_334m, 60_000m), (first.Summary.HealthEmployee, second.Summary.HealthEmployee));
        Assert.Equal(109_334m, first.Summary.PensionEmployee + second.Summary.PensionEmployee);
        Assert.Equal(10_500m, first.Summary.Arl + second.Summary.Arl);
        Assert.Equal(80_000m, first.Summary.CompensationFund + second.Summary.CompensationFund);
        Assert.Equal(128_408m, first.Summary.Severance);
        Assert.Equal(66_660m, Traced(second.Lines.Single(line => line.Code == "ibc"), "Complementos de ausencia del mes"));
    }

    // Una prórroga empieza en el día 11: no hay días 1 ni 2 que completar. 6 × 66.670 = 400.020.
    [Fact]
    public void AnExtensionDoesNotRepeatTheTopUp()
    {
        var result = Run("2026-11-16", Salary, Absence("2026-11-25", "2026-11-30", firstDay: 11, topUp: Top));

        Assert.Empty(TopUpLines(result));
        Assert.Equal(400_020m, result.Summary.AbsencePay);
    }

    // IBC 4.500.000: legal de los días 1-2 = 4.500.000 × 0,6667 × 2 ÷ 30 = 200.010, más que los 200.000 de salario. La línea queda en 0.
    [Fact]
    public void WhenTheLegalValueCoversTheSalaryTheTopUpIsZero()
    {
        var result = Run("2026-11-01", Salary, Absence("2026-11-06", "2026-11-15", ibc: 4_500_000m, topUp: Top));

        Assert.Equal(0m, Assert.Single(TopUpLines(result)).Amount);
    }

    // Del 15 al 18: el día 1 en la primera (100.000 − 66.670 = 33.330) y el día 2 en la segunda (otros 33.330). Primera: IBC =
    //   1.400.000 + 66.670 + 33.330 = 1.500.000. Del mes: 2.600.000 de salario + 266.680 + 66.660 = 2.933.340.
    [Fact]
    public void DayTwoInTheSecondHalfIsCompletedThereAndTheMonthKeepsTheFirstHalfsTopUp()
    {
        var (first, second) = Month("2026-11-01", "2026-11-16", input => input, Absence("2026-11-15", "2026-11-18", topUp: Top));

        Assert.Equal(66_670m, AbsenceLine(first).Amount);
        Assert.Equal(33_330m, Assert.Single(TopUpLines(first)).Amount);
        Assert.Equal(1_500_000m, Amount(first, "ibc"));
        Assert.Equal(33_330m, Assert.Single(first.Month.Absences!).TopUp);
        Assert.Equal(200_010m, AbsenceLine(second).Amount);
        Assert.Equal(33_330m, Assert.Single(TopUpLines(second)).Amount);
        Assert.Equal(2_933_340m, Amount(second, "ibc"));
    }

    // El día 1 (6 de noviembre) a 3.000.000 y el día 2 (7) a 3.600.000: (3.000.000 + 3.600.000) ÷ 30 = 220.000 − 133.340 = 86.660.
    //   El auxilio legal mira el IBC anterior y no se mueve.
    [Fact]
    public void ARaiseOnDayTwoCompletesWithTheSalaryOfEachDay()
    {
        SalarySegmentSource[] salaries =
        [
            new(new DateOnly(2025, 1, 1), 3_000_000m, false),
            new(new DateOnly(2026, 11, 7), 3_600_000m, false),
        ];
        var input = Input(D("2026-11-01"), Salary) with { Salaries = salaries };

        var result = PayrollEngine.Liquidate(With(input, Absence("2026-11-06", "2026-11-15", topUp: Top)));

        Assert.Equal(86_660m, Assert.Single(TopUpLines(result)).Amount);
        Assert.Equal(666_700m, AbsenceLine(result).Amount);
    }

    // R-2: un acumulado guardado sin el campo se sigue leyendo; sin lo pagado, la primera quincena se recalcula como antes.
    [Fact]
    public void R2AMonthSavedWithoutTheAbsencesStillCloses()
    {
        var absence = Absence("2026-11-11", "2026-11-20");
        var first = Run("2026-11-01", Salary, absence);

        var second = PayrollEngine.Liquidate(
            With(Input(D("2026-11-16"), Salary), absence) with { Prior = first.Month with { Absences = null } });

        Assert.NotNull(first.Month.Absences);
        Assert.Equal((333_350m, 333_350m), (first.Summary.AbsencePay, second.Summary.AbsencePay));
    }

    // Invariante del redondeo: lo pagado en las dos quincenas es siempre el redondeo del valor del mes entero.
    [Fact]
    public void TheTwoHalvesAlwaysAddUpToTheRoundedMonth()
    {
        foreach (var type in new[] { AbsenceType.GeneralIllness, AbsenceType.WorkAccident, AbsenceType.PaidLeave })
        {
            foreach (var ibc in new[] { 1_750_905m, 2_333_333m, 3_141_593m, 7_777_777m })
            {
                for (var days = 1; days <= 15; days++)
                {
                    var absence = Absence("2026-11-16", "2026-11-16", type: type, ibc: ibc) with
                    {
                        StartDate = D("2026-11-16").AddDays(-days),
                        EndDate = D("2026-11-16").AddDays(days - 1),
                    };
                    var (first, second) = Month(
                        "2026-11-01", "2026-11-16", input => input with { Salaries = [input.Salaries[0] with { MonthlyAmount = ibc }] }, absence);

                    var daily = type switch
                    {
                        AbsenceType.GeneralIllness => Math.Max(ibc * 0.6667m, Smmlv),
                        AbsenceType.WorkAccident => Math.Max(ibc, Smmlv),
                        _ => ibc,
                    };
                    Assert.Equal((days, days), (first.AbsenceDays, second.AbsenceDays));
                    Assert.Equal(PayrollRounding.ToPeso(daily * 2 * days / 30m), first.Summary.AbsencePay + second.Summary.AbsencePay);
                }
            }
        }
    }

    // Invariante de días: trabajados + vacaciones + ausencias = días que cubre el contrato, y ninguno es negativo.
    [Fact]
    public void TheDaysAlwaysAddUpToWhatTheContractCovers()
    {
        foreach (var periodDay in new[] { "2026-11-01", "2026-12-16", "2027-02-16", "2028-02-16" })
        {
            var (start, end, _) = QuincenaCalendar.Containing(D(periodDay));
            foreach (var contractStart in new[] { new DateOnly(2025, 1, 1), start.AddDays(4) })
            {
                for (var from = start; from <= end; from = from.AddDays(1))
                {
                    for (var to = from; to <= end; to = to.AddDays(1))
                    {
                        var vacations = from > start.AddDays(5)
                            ? new[] { Vacation(start.AddDays(4), start.AddDays(5), paidHere: true) }
                            : [];
                        var input = Input(start, Salary) with
                        {
                            ContractStart = contractStart,
                            Salaries = [new SalarySegmentSource(contractStart, Salary, false)],
                            Vacations = vacations,
                        };
                        var covered = WorkedDaysRule.Compute(input.Period, contractStart, null).Days;

                        var result = PayrollEngine.Liquidate(
                            With(input, Absence("2026-01-01", "2026-01-01") with { StartDate = from, EndDate = to }));

                        Assert.True(result is { WorkedDays: >= 0, VacationDays: >= 0, AbsenceDays: >= 0 }, $"{from}..{to}");
                        Assert.Equal(covered, result.WorkedDays + result.VacationDays + result.AbsenceDays);
                        Assert.Equal(PayrollRounding.ToPeso(Salary * result.WorkedDays / 30m), result.Summary.Salary);
                    }
                }
            }
        }
    }

    // Dos ausencias de tipos distintos en la misma quincena: cada una su línea. Incapacidad 2-3 (133.340) y licencia 5 (100.000).
    [Fact]
    public void EachAbsenceHasItsOwnLine()
    {
        var result = Run(
            "2026-11-01",
            Salary,
            Absence("2026-11-02", "2026-11-03"),
            Absence("2026-11-05", "2026-11-05", type: AbsenceType.PaidLeave));

        Assert.Equal((12, 3), (result.WorkedDays, result.AbsenceDays));
        Assert.Equal(
            [133_340m, 100_000m],
            result.Lines.Where(line => line.Code.StartsWith("absence:", StringComparison.Ordinal)).Select(line => line.Amount));
        Assert.Equal(233_340m, result.Summary.AbsencePay);
    }

    [Fact]
    public void AnIllnessWithoutTheLegalRatesIsAnError()
    {
        var input = Input(D("2026-11-01"), Salary);
        input = input with { Legal = input.Legal with { GeneralIllnessFirst90DaysRate = null, GeneralIllnessAfter90DaysRate = null } };

        Assert.Throws<InvalidOperationException>(() => PayrollEngine.Liquidate(With(input, Absence("2026-11-06", "2026-11-07"))));
        Assert.Equal(
            200_000m,
            PayrollEngine.Liquidate(With(input, Absence("2026-11-06", "2026-11-07", type: AbsenceType.WorkAccident))).Summary.AbsencePay);
    }
}
