namespace Modules.Payroll.Application;

/// <summary>El desenlace de una revisión: viaja con su nombre en el evento <c>payroll.leave-request.reviewed.v1</c>.</summary>
public enum LeaveRequestNoticeOutcome
{
    Approved,
    Rejected,
    Annulled,
}

/// <summary>
/// Una solicitud nueva para un aprobador. Sólo lo que el aviso necesita: nunca el tipo, las notas ni el soporte, que pueden ser datos
/// de salud. <paramref name="CompensatedDays"/> sólo lo lleva una compensada en dinero, que no tiene fechas propias (guarda la del
/// pedido): el aviso nombra sus días en vez del rango.
/// </summary>
public sealed record LeaveRequestSubmittedNotice(
    Guid TenantId,
    Guid RecipientUserId,
    Guid RequestId,
    Guid EmployeeId,
    string EmployeeName,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal? CompensatedDays,
    DateTimeOffset OccurredAt);

/// <summary>
/// Una solicitud revisada, para el empleado. El motivo sólo viaja en un rechazo y <paramref name="CompensatedDays"/> sólo en una
/// compensada en dinero.
/// </summary>
public sealed record LeaveRequestReviewedNotice(
    Guid TenantId,
    Guid RecipientUserId,
    Guid RequestId,
    LeaveRequestNoticeOutcome Outcome,
    DateOnly StartDate,
    DateOnly EndDate,
    string? RejectionReason,
    decimal? CompensatedDays,
    DateTimeOffset OccurredAt);

/// <summary>
/// El puerto por el que Payroll deja sus avisos en el outbox de la plataforma (spec 2026-12-14). No guarda: el mensaje viaja con el
/// <c>SaveChangesAsync</c> del caso de uso, así que sin cambio no hay aviso.
/// </summary>
public interface ILeaveRequestNoticePublisher
{
    void AddSubmitted(LeaveRequestSubmittedNotice notice);

    void AddReviewed(LeaveRequestReviewedNotice notice);
}
