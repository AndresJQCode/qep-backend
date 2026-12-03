namespace Modules.Payroll.Domain;

/// <summary>
/// Los conceptos del sistema (R-11): los doce de siempre (siete horas, cuatro ingresos y una deducción) y 31 más de fábrica. Las claves
/// nuevas van al final: ninguna se quita ni se renombra después de desplegar, porque la pantalla las reconoce por su texto.
/// </summary>
public enum SystemConceptKey
{
    ExtraDay,
    ExtraNight,
    NightSurcharge,
    SundaySurcharge,
    ExtraSundayDay,
    ExtraSundayNight,
    NightSundaySurcharge,
    Commissions,
    PrestationalBonus,
    SalaryAdvance,
    OtherIncome,
    OtherDeduction,

    // Ingresos de fábrica.
    ChristmasBonus,
    ServiceBonusAdjustment,
    ComputerRental,
    FoodAllowance,
    EducationAllowance,
    MobilityAllowance,
    HealthAllowance,
    WorkToolsAllowance,
    DiscretionaryBonus,
    PerformanceBonus,
    NonPrestationalBonus,
    GroceryVoucher,
    WorkClothing,
    ProfessionalFees,
    OtherNonPrestationalIncome,
    Referral,
    BenefitsTrainReferral,
    OccasionalBonus,
    ProfitSharing,
    ExtralegalBonuses,
    OccasionalTravelAllowance,

    // Deducciones de fábrica. Retefuente, AFC, AVC y pensiones voluntarias son un valor digitado: no cambian ninguna base.
    AfcContribution,
    AvcContribution,
    VoluntaryPensionFund,
    VoluntaryMandatoryPensionFund,
    MobilePhone,
    EmployeeLoan,
    IncomeTaxWithholding,
    BeneficiarySocialSecurity,
    FreeInvestmentLoan,
    Loan,

    // Pagos de prestaciones sociales (CST art. 128): ingresos fuera de toda base. El motor los reconoce por id, no por nombre.
    SeverancePayment,
    SeveranceInterestPayment,
}
