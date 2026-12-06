namespace Modules.Payroll.Domain;

/// <summary>Un concepto del sistema: no es una fila, su id es fijo y es igual en todos los tenants (R-11).</summary>
/// <param name="DefaultOccasional">La sugerencia de «ocasional»; sólo con <paramref name="DefaultSalaryConstitutive"/> en falso.</param>
/// <param name="YieldsToOwn">
/// Los 31 de fábrica ceden ante un concepto propio activo del mismo tipo y nombre (el de la empresa conserva sus capturas, su
/// Excel y sus sugerencias); los doce de siempre nunca ceden. No viaja en el contrato HTTP.
/// </param>
public sealed record SystemConcept(
    Guid Id,
    SystemConceptKey Key,
    ConceptKind Kind,
    string Name,
    bool? DefaultSalaryConstitutive,
    bool DefaultOccasional = false,
    bool YieldsToOwn = false);

/// <summary>
/// La tabla de conceptos del sistema del contrato HTTP, en su orden: horas, ingresos (los cuatro de siempre y luego los de fábrica) y
/// deducciones («Otra deducción» y luego las de fábrica). Ningún id ni clave se quita ni cambia después de desplegar: un id
/// desconocido hace fallar la liquidación.
/// </summary>
public static class SystemConcepts
{
    public static IReadOnlyList<SystemConcept> All { get; } =
    [
        Overtime("00000000-0000-0000-0001-000000000001", SystemConceptKey.ExtraDay, "Hora extra diurna"),
        Overtime("00000000-0000-0000-0001-000000000002", SystemConceptKey.ExtraNight, "Hora extra nocturna"),
        Overtime("00000000-0000-0000-0001-000000000003", SystemConceptKey.NightSurcharge, "Recargo nocturno"),
        Overtime("00000000-0000-0000-0001-000000000004", SystemConceptKey.SundaySurcharge, "Recargo dominical y festivo"),
        Overtime("00000000-0000-0000-0001-000000000005", SystemConceptKey.ExtraSundayDay, "Hora extra dominical diurna"),
        Overtime("00000000-0000-0000-0001-000000000006", SystemConceptKey.ExtraSundayNight, "Hora extra dominical nocturna"),
        Overtime("00000000-0000-0000-0001-000000000007", SystemConceptKey.NightSundaySurcharge, "Recargo nocturno dominical"),
        Income("00000000-0000-0000-0002-000000000001", SystemConceptKey.Commissions, "Comisiones", true),
        Income("00000000-0000-0000-0002-000000000002", SystemConceptKey.PrestationalBonus, "Bonificación prestacional", true),
        Income("00000000-0000-0000-0002-000000000003", SystemConceptKey.SalaryAdvance, "Anticipo de salario", null),
        Income("00000000-0000-0000-0002-000000000004", SystemConceptKey.OtherIncome, "Otros ingresos", null),
        Factory("00000000-0000-0000-0002-000000000005", SystemConceptKey.ChristmasBonus, "Aguinaldo"),
        Factory("00000000-0000-0000-0002-000000000006", SystemConceptKey.ServiceBonusAdjustment, "Ajuste Prima de Servicios"),
        Factory("00000000-0000-0000-0002-000000000007", SystemConceptKey.ComputerRental, "Alquiler Equipo de Cómputo"),
        Factory("00000000-0000-0000-0002-000000000008", SystemConceptKey.FoodAllowance, "Auxilio de Alimentación"),
        Factory("00000000-0000-0000-0002-000000000009", SystemConceptKey.EducationAllowance, "Auxilio de Estudio"),
        Factory("00000000-0000-0000-0002-000000000010", SystemConceptKey.MobilityAllowance, "Auxilio de movilización"),
        Factory("00000000-0000-0000-0002-000000000011", SystemConceptKey.HealthAllowance, "Auxilio de Salud"),
        Factory("00000000-0000-0000-0002-000000000012", SystemConceptKey.WorkToolsAllowance, "Auxilio Elementos de Trabajo"),
        Factory("00000000-0000-0000-0002-000000000013", SystemConceptKey.DiscretionaryBonus, "Bonificación a mera liberalidad"),
        Factory("00000000-0000-0000-0002-000000000014", SystemConceptKey.PerformanceBonus, "Bonificación extralegal por desempeño"),
        Factory("00000000-0000-0000-0002-000000000015", SystemConceptKey.NonPrestationalBonus, "Bonificación no prestacional"),
        Factory("00000000-0000-0000-0002-000000000016", SystemConceptKey.GroceryVoucher, "Bono canasta"),
        Factory("00000000-0000-0000-0002-000000000017", SystemConceptKey.WorkClothing, "Dotación"),
        Factory("00000000-0000-0000-0002-000000000018", SystemConceptKey.ProfessionalFees, "Honorarios"),
        Factory("00000000-0000-0000-0002-000000000019", SystemConceptKey.OtherNonPrestationalIncome, "Otros ingresos no prestacionales"),
        Factory("00000000-0000-0000-0002-000000000020", SystemConceptKey.Referral, "Referido"),
        Factory("00000000-0000-0000-0002-000000000021", SystemConceptKey.BenefitsTrainReferral, "Tren de Beneficios / Referido"),
        Factory("00000000-0000-0000-0002-000000000022", SystemConceptKey.OccasionalBonus, "Bonificación ocasional", occasional: true),
        Factory("00000000-0000-0000-0002-000000000023", SystemConceptKey.ProfitSharing, "Participación de Utilidades", occasional: true),
        Factory("00000000-0000-0000-0002-000000000024", SystemConceptKey.ExtralegalBonuses, "Primas extralegales", occasional: true),
        Factory("00000000-0000-0000-0002-000000000025", SystemConceptKey.OccasionalTravelAllowance, "Viáticos ocasionales", occasional: true),
        new SystemConcept(
            Guid.Parse("00000000-0000-0000-0003-000000000001"),
            SystemConceptKey.OtherDeduction,
            ConceptKind.Deduction,
            "Otra deducción",
            null),
        FactoryDeduction("00000000-0000-0000-0003-000000000002", SystemConceptKey.AfcContribution, "Aportes voluntarios a cuentas AFC"),
        FactoryDeduction("00000000-0000-0000-0003-000000000003", SystemConceptKey.AvcContribution, "Aportes voluntarios a cuentas AVC"),
        FactoryDeduction(
            "00000000-0000-0000-0003-000000000004", SystemConceptKey.VoluntaryPensionFund,
            "Aportes voluntarios a fondos de pensiones (no obligatorias)"),
        FactoryDeduction(
            "00000000-0000-0000-0003-000000000005", SystemConceptKey.VoluntaryMandatoryPensionFund,
            "Aportes voluntarios a fondos de pensiones obligatorias"),
        FactoryDeduction("00000000-0000-0000-0003-000000000006", SystemConceptKey.MobilePhone, "Celular"),
        // El …0003-000000000007 fue «Día Familia Aux Transporte», retirado antes de desplegar: no se reutiliza.
        FactoryDeduction("00000000-0000-0000-0003-000000000008", SystemConceptKey.EmployeeLoan, "Préstamo a Empleado"),
        FactoryDeduction("00000000-0000-0000-0003-000000000009", SystemConceptKey.IncomeTaxWithholding, "Retención en la Fuente"),
        FactoryDeduction("00000000-0000-0000-0003-000000000010", SystemConceptKey.BeneficiarySocialSecurity, "Seguridad Social Beneficiario"),
        FactoryDeduction("00000000-0000-0000-0003-000000000011", SystemConceptKey.FreeInvestmentLoan, "Libre Inversión"),
        FactoryDeduction("00000000-0000-0000-0003-000000000012", SystemConceptKey.Loan, "Préstamo"),
        // Spec 2026-12-03: what the employer pays of a social benefit already provisioned (CST art. 249; Ley 50 art. 99). Ingresos con
        // ids de su serie, pero al final de la tabla: nada de lo que ya existía cambia de posición.
        Factory("00000000-0000-0000-0002-000000000026", SystemConceptKey.SeverancePayment, "Pago de cesantías"),
        Factory("00000000-0000-0000-0002-000000000027", SystemConceptKey.SeveranceInterestPayment, "Pago de intereses a las cesantías"),
    ];

    /// <summary>The id of the system «Pago de cesantías».</summary>
    public static Guid SeverancePaymentId { get; } = Guid.Parse("00000000-0000-0000-0002-000000000026");

    /// <summary>The id of the system «Pago de intereses a las cesantías».</summary>
    public static Guid SeveranceInterestPaymentId { get; } = Guid.Parse("00000000-0000-0000-0002-000000000027");

    public static SystemConcept? Find(Guid id) => All.FirstOrDefault(concept => concept.Id == id);

    /// <summary>
    /// Is <paramref name="id"/> one of the two system payments of a social benefit? By id only: an own concept with the same name
    /// keeps its own treatment (it yields, spec 2026-12-03).
    /// </summary>
    public static bool IsBenefitPayment(Guid id) => id == SeverancePaymentId || id == SeveranceInterestPaymentId;

    private static SystemConcept Overtime(string id, SystemConceptKey key, string name) =>
        new(Guid.Parse(id), key, ConceptKind.Overtime, name, null);

    private static SystemConcept Income(string id, SystemConceptKey key, string name, bool? defaultSalaryConstitutive) =>
        new(Guid.Parse(id), key, ConceptKind.Income, name, defaultSalaryConstitutive);

    /// <summary>Un ingreso de fábrica: no constitutivo de salario, y ocasional sólo donde el nombre lo dice.</summary>
    private static SystemConcept Factory(string id, SystemConceptKey key, string name, bool occasional = false) =>
        new(Guid.Parse(id), key, ConceptKind.Income, name, false, occasional, YieldsToOwn: true);

    private static SystemConcept FactoryDeduction(string id, SystemConceptKey key, string name) =>
        new(Guid.Parse(id), key, ConceptKind.Deduction, name, null, YieldsToOwn: true);
}
