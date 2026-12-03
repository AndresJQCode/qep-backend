using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests.Engine;

public sealed class SystemConceptsTests
{
    private const ConceptKind Overtime = ConceptKind.Overtime;
    private const ConceptKind Income = ConceptKind.Income;
    private const ConceptKind Deduction = ConceptKind.Deduction;

    // The contract table of the spec «Nómina: catálogo de conceptos listo de fábrica»: id, key, name, kind, constitutive, occasional.
    // Literal on purpose: a used id is never removed or changed after deploying (an unknown id fails the liquidation).
    private static readonly (string Id, SystemConceptKey Key, string Name, ConceptKind Kind, bool? Constitutive, bool Occasional)[] Expected =
    [
        ("00000000-0000-0000-0001-000000000001", SystemConceptKey.ExtraDay, "Hora extra diurna", Overtime, null, false),
        ("00000000-0000-0000-0001-000000000002", SystemConceptKey.ExtraNight, "Hora extra nocturna", Overtime, null, false),
        ("00000000-0000-0000-0001-000000000003", SystemConceptKey.NightSurcharge, "Recargo nocturno", Overtime, null, false),
        ("00000000-0000-0000-0001-000000000004", SystemConceptKey.SundaySurcharge, "Recargo dominical y festivo", Overtime, null, false),
        ("00000000-0000-0000-0001-000000000005", SystemConceptKey.ExtraSundayDay, "Hora extra dominical diurna", Overtime, null, false),
        ("00000000-0000-0000-0001-000000000006", SystemConceptKey.ExtraSundayNight, "Hora extra dominical nocturna", Overtime, null, false),
        ("00000000-0000-0000-0001-000000000007", SystemConceptKey.NightSundaySurcharge, "Recargo nocturno dominical", Overtime, null, false),
        ("00000000-0000-0000-0002-000000000001", SystemConceptKey.Commissions, "Comisiones", Income, true, false),
        ("00000000-0000-0000-0002-000000000002", SystemConceptKey.PrestationalBonus, "Bonificación prestacional", Income, true, false),
        ("00000000-0000-0000-0002-000000000003", SystemConceptKey.SalaryAdvance, "Anticipo de salario", Income, null, false),
        ("00000000-0000-0000-0002-000000000004", SystemConceptKey.OtherIncome, "Otros ingresos", Income, null, false),
        ("00000000-0000-0000-0002-000000000005", SystemConceptKey.ChristmasBonus, "Aguinaldo", Income, false, false),
        ("00000000-0000-0000-0002-000000000006", SystemConceptKey.ServiceBonusAdjustment, "Ajuste Prima de Servicios", Income, false, false),
        ("00000000-0000-0000-0002-000000000007", SystemConceptKey.ComputerRental, "Alquiler Equipo de Cómputo", Income, false, false),
        ("00000000-0000-0000-0002-000000000008", SystemConceptKey.FoodAllowance, "Auxilio de Alimentación", Income, false, false),
        ("00000000-0000-0000-0002-000000000009", SystemConceptKey.EducationAllowance, "Auxilio de Estudio", Income, false, false),
        ("00000000-0000-0000-0002-000000000010", SystemConceptKey.MobilityAllowance, "Auxilio de movilización", Income, false, false),
        ("00000000-0000-0000-0002-000000000011", SystemConceptKey.HealthAllowance, "Auxilio de Salud", Income, false, false),
        ("00000000-0000-0000-0002-000000000012", SystemConceptKey.WorkToolsAllowance, "Auxilio Elementos de Trabajo", Income, false, false),
        ("00000000-0000-0000-0002-000000000013", SystemConceptKey.DiscretionaryBonus, "Bonificación a mera liberalidad", Income, false, false),
        ("00000000-0000-0000-0002-000000000014", SystemConceptKey.PerformanceBonus, "Bonificación extralegal por desempeño", Income, false, false),
        ("00000000-0000-0000-0002-000000000015", SystemConceptKey.NonPrestationalBonus, "Bonificación no prestacional", Income, false, false),
        ("00000000-0000-0000-0002-000000000016", SystemConceptKey.GroceryVoucher, "Bono canasta", Income, false, false),
        ("00000000-0000-0000-0002-000000000017", SystemConceptKey.WorkClothing, "Dotación", Income, false, false),
        ("00000000-0000-0000-0002-000000000018", SystemConceptKey.ProfessionalFees, "Honorarios", Income, false, false),
        ("00000000-0000-0000-0002-000000000019", SystemConceptKey.OtherNonPrestationalIncome, "Otros ingresos no prestacionales", Income, false, false),
        ("00000000-0000-0000-0002-000000000020", SystemConceptKey.Referral, "Referido", Income, false, false),
        ("00000000-0000-0000-0002-000000000021", SystemConceptKey.BenefitsTrainReferral, "Tren de Beneficios / Referido", Income, false, false),
        ("00000000-0000-0000-0002-000000000022", SystemConceptKey.OccasionalBonus, "Bonificación ocasional", Income, false, true),
        ("00000000-0000-0000-0002-000000000023", SystemConceptKey.ProfitSharing, "Participación de Utilidades", Income, false, true),
        ("00000000-0000-0000-0002-000000000024", SystemConceptKey.ExtralegalBonuses, "Primas extralegales", Income, false, true),
        ("00000000-0000-0000-0002-000000000025", SystemConceptKey.OccasionalTravelAllowance, "Viáticos ocasionales", Income, false, true),
        ("00000000-0000-0000-0003-000000000001", SystemConceptKey.OtherDeduction, "Otra deducción", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000002", SystemConceptKey.AfcContribution, "Aportes voluntarios a cuentas AFC", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000003", SystemConceptKey.AvcContribution, "Aportes voluntarios a cuentas AVC", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000004", SystemConceptKey.VoluntaryPensionFund, "Aportes voluntarios a fondos de pensiones (no obligatorias)", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000005", SystemConceptKey.VoluntaryMandatoryPensionFund, "Aportes voluntarios a fondos de pensiones obligatorias", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000006", SystemConceptKey.MobilePhone, "Celular", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000008", SystemConceptKey.EmployeeLoan, "Préstamo a Empleado", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000009", SystemConceptKey.IncomeTaxWithholding, "Retención en la Fuente", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000010", SystemConceptKey.BeneficiarySocialSecurity, "Seguridad Social Beneficiario", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000011", SystemConceptKey.FreeInvestmentLoan, "Libre Inversión", Deduction, null, false),
        ("00000000-0000-0000-0003-000000000012", SystemConceptKey.Loan, "Préstamo", Deduction, null, false),
        ("00000000-0000-0000-0002-000000000026", SystemConceptKey.SeverancePayment, "Pago de cesantías", Income, false, false),
        ("00000000-0000-0000-0002-000000000027", SystemConceptKey.SeveranceInterestPayment, "Pago de intereses a las cesantías", Income, false, false),
    ];

    [Fact]
    public void TheFortyFiveSystemConceptsHaveTheContractTable()
    {
        Assert.Equal(45, Expected.Length);
        Assert.Equal(Expected.Length, SystemConcepts.All.Count);
        for (var index = 0; index < Expected.Length; index++)
        {
            var concept = SystemConcepts.All[index];
            Assert.Equal(Guid.Parse(Expected[index].Id), concept.Id);
            Assert.Equal(Expected[index].Key, concept.Key);
            Assert.Equal(Expected[index].Name, concept.Name);
            Assert.Equal(Expected[index].Kind, concept.Kind);
            Assert.Equal(Expected[index].Constitutive, concept.DefaultSalaryConstitutive);
            Assert.Equal(Expected[index].Occasional, concept.DefaultOccasional);
            Assert.Same(concept, SystemConcepts.Find(concept.Id));
        }
    }

    // Positions 0-10 (hours and the four incomes of today) and 32 («Otra deducción») are the twelve that exist since before.
    [Fact]
    public void OnlyTheThirtyThreeNewOnesYieldToAnOwnHomonym() =>
        Assert.Equal(
            Expected.Select((_, index) => index is >= 11 and <= 31 or >= 33).ToArray(),
            SystemConcepts.All.Select(concept => concept.YieldsToOwn).ToArray());

    // Spec 2026-12-03 «vacaciones compensadas y pago de cesantías»: the two payments of a social benefit go after everything that
    // existed, with ids of the income series, and are recognised by id (never by name: an own homonym keeps its own treatment).
    [Fact]
    public void PaymentConceptsAreAtTheEndWithFixedIds()
    {
        var severance = SystemConcepts.All[^2];
        var interest = SystemConcepts.All[^1];

        Assert.Equal((Guid.Parse("00000000-0000-0000-0002-000000000026"), SystemConceptKey.SeverancePayment), (severance.Id, severance.Key));
        Assert.Equal((Guid.Parse("00000000-0000-0000-0002-000000000027"), SystemConceptKey.SeveranceInterestPayment), (interest.Id, interest.Key));
        Assert.Equal([SystemConceptKey.SeverancePayment, SystemConceptKey.SeveranceInterestPayment], Enum.GetValues<SystemConceptKey>()[^2..]);
        Assert.All([severance, interest], concept =>
        {
            Assert.Equal(ConceptKind.Income, concept.Kind);
            Assert.False(concept.DefaultSalaryConstitutive);
            Assert.False(concept.DefaultOccasional);
            Assert.True(concept.YieldsToOwn);
        });
        Assert.True(SystemConcepts.IsBenefitPayment(severance.Id));
        Assert.True(SystemConcepts.IsBenefitPayment(interest.Id));
        Assert.False(SystemConcepts.IsBenefitPayment(SystemConcepts.All[10].Id));
        Assert.False(SystemConcepts.IsBenefitPayment(Guid.NewGuid()));
    }

    [Fact]
    public void TheTwelveOfTodayKeepTheirIdKeyAndName()
    {
        var today = SystemConcepts.All.Where(concept => !concept.YieldsToOwn).ToList();

        Assert.Equal(12, today.Count);
        Assert.Equal(33, SystemConcepts.All.Count(concept => concept.YieldsToOwn));
        Assert.Equal(
            [
                "00000000-0000-0000-0001-000000000001", "00000000-0000-0000-0001-000000000002", "00000000-0000-0000-0001-000000000003",
                "00000000-0000-0000-0001-000000000004", "00000000-0000-0000-0001-000000000005", "00000000-0000-0000-0001-000000000006",
                "00000000-0000-0000-0001-000000000007", "00000000-0000-0000-0002-000000000001", "00000000-0000-0000-0002-000000000002",
                "00000000-0000-0000-0002-000000000003", "00000000-0000-0000-0002-000000000004", "00000000-0000-0000-0003-000000000001",
            ],
            today.Select(concept => concept.Id.ToString()));
    }

    [Fact]
    public void IdsAndKeysAreUnique()
    {
        Assert.Equal(SystemConcepts.All.Count, SystemConcepts.All.Select(concept => concept.Id).Distinct().Count());
        Assert.Equal(SystemConcepts.All.Count, SystemConcepts.All.Select(concept => concept.Key).Distinct().Count());
    }

    // Across kinds too: the importation matches a name without looking at the kind.
    [Fact]
    public void FoldedNamesAreUnique() =>
        Assert.Equal(
            SystemConcepts.All.Count,
            SystemConcepts.All.Select(concept => PayrollText.Fold(concept.Name)).Distinct().Count());

    [Fact]
    public void NamesFitTheOwnNameLimit() =>
        Assert.All(SystemConcepts.All, concept => Assert.True(concept.Name.Length <= 80, concept.Name));

    [Fact]
    public void OnlyFourAreOccasionalAndAllOfThemAreNotSalary()
    {
        var occasional = SystemConcepts.All.Where(concept => concept.DefaultOccasional).ToList();

        Assert.Equal(
            [
                SystemConceptKey.OccasionalBonus, SystemConceptKey.ProfitSharing, SystemConceptKey.ExtralegalBonuses,
                SystemConceptKey.OccasionalTravelAllowance,
            ],
            occasional.Select(concept => concept.Key));
        Assert.All(occasional, concept => Assert.False(concept.DefaultSalaryConstitutive));
    }

    [Fact]
    public void AnUnknownIdIsNotASystemConcept() => Assert.Null(SystemConcepts.Find(Guid.NewGuid()));
}
