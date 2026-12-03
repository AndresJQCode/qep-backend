namespace Modules.Payroll.Domain;

/// <summary>Qué le falta a un empleado liquidable para poder liquidarlo: bloquea la liquidación de todo el período (R-15).</summary>
public enum BlockerReason
{
    MissingSalary,
    MissingWorkplace,
    MissingRiskClass,
    VacationOutsideContract,

    /// <summary>Tiene en el mes, hasta esta quincena, un día de ausencia que la nómina no liquida (<see cref="AbsenceSupport"/>).</summary>
    AbsenceNotSupported,
    AbsenceOutsideContract,
    AbsenceOverlapsVacation,
}
