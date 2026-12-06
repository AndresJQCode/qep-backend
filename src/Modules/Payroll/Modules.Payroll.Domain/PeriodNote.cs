namespace Modules.Payroll.Domain;

/// <summary>
/// La observación de quien liquida sobre un empleado en una quincena (spec 2026-12-03): una por período y empleado, dentro del
/// agregado <see cref="PayrollPeriod"/>. Existe sin capturas y sin liquidar, y no entra en la huella ni en el resultado: no puede
/// cambiar una cifra. Es texto libre y puede traer datos de salud (Ley 1581): nunca va a la auditoría, a los eventos ni a un log.
/// </summary>
public sealed class PeriodNote
{
    private PeriodNote()
    {
    }

    internal PeriodNote(PayrollPeriodId periodId, Guid employeeId, string text)
    {
        PeriodId = periodId;
        EmployeeId = employeeId;
        Text = text;
    }

    public PayrollPeriodId PeriodId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public string Text { get; private set; } = string.Empty;

    internal void Replace(string text) => Text = text;
}
