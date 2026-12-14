namespace Modules.Payroll.Domain;

/// <summary>Las reglas que dependen sólo del tipo de una Solicitud (spec 2026-12-14).</summary>
public static class LeaveRequestTypes
{
    public static bool IsAbsence(LeaveRequestType type) =>
        type is not (LeaveRequestType.Vacation or LeaveRequestType.CompensatedVacation);

    /// <summary>Vacaciones pagadas en dinero (CST art. 189): no ocupan días ni son una ausencia.</summary>
    public static bool IsCompensation(LeaveRequestType type) => type == LeaveRequestType.CompensatedVacation;

    /// <summary>La ausencia en nómina que crea la aprobación: la del mismo nombre.</summary>
    public static AbsenceType AbsenceTypeOf(LeaveRequestType type) => type switch
    {
        LeaveRequestType.GeneralIllness => AbsenceType.GeneralIllness,
        LeaveRequestType.WorkAccident => AbsenceType.WorkAccident,
        LeaveRequestType.Maternity => AbsenceType.Maternity,
        LeaveRequestType.Paternity => AbsenceType.Paternity,
        LeaveRequestType.PaidLeave => AbsenceType.PaidLeave,
        LeaveRequestType.UnpaidLeave => AbsenceType.UnpaidLeave,
        _ => throw new ArgumentException("This request type is not an absence.", nameof(type)),
    };

    /// <summary>Incapacidades, maternidad y paternidad piden soporte; las licencias y las vacaciones no.</summary>
    public static bool RequiresAttachment(LeaveRequestType type) => type is
        LeaveRequestType.GeneralIllness or LeaveRequestType.WorkAccident
        or LeaveRequestType.Maternity or LeaveRequestType.Paternity;

    public static bool CanBeExtension(LeaveRequestType type) =>
        IsAbsence(type) && AbsenceChain.CanExtend(AbsenceTypeOf(type));
}
