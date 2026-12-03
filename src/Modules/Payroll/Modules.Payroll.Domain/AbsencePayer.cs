namespace Modules.Payroll.Domain;

/// <summary>
/// Quién paga un día de ausencia. <see cref="PensionFund"/> es sólo de la incapacidad común desde el día 181 (D-14): R1 lo muestra y
/// bloquea al empleado, no calcula su valor.
/// </summary>
public enum AbsencePayer
{
    Employer,
    Eps,
    Arl,
    PensionFund,
}
