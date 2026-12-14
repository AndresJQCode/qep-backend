namespace Modules.Payroll.Domain;

/// <summary>
/// Qué se pide. Salvo <see cref="Vacation"/> y <see cref="CompensatedVacation"/>, cada miembro es una ausencia y lleva el mismo
/// nombre que su <see cref="AbsenceType"/> (ver <see cref="LeaveRequestTypes"/>). El tipo es un dato sensible: nunca viaja a logs, auditoría,
/// eventos ni mensajes de error.
/// </summary>
public enum LeaveRequestType
{
    Vacation,
    GeneralIllness,
    WorkAccident,
    Maternity,
    Paternity,
    PaidLeave,
    UnpaidLeave,
    CompensatedVacation,
}
