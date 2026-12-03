namespace Modules.Payroll.Domain;

/// <summary>
/// Qué ausencia es (spec 2026-12-03, D-1). El tipo ya es un dato sensible (salud, maternidad): nunca viaja a logs, auditoría,
/// eventos ni mensajes de error.
/// </summary>
public enum AbsenceType
{
    GeneralIllness,
    WorkAccident,
    Maternity,
    Paternity,
    PaidLeave,
    UnpaidLeave,
}
