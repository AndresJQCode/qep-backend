namespace Modules.Payroll.Application;

/// <summary>
/// El cuerpo del rechazo de una solicitud. El motivo es nullable para que el validador responda 422 por campo, también cuando
/// llega sin cuerpo; el empleado lo lee en su lista.
/// </summary>
public sealed record LeaveRequestRejectRequest(string? RejectionReason);
