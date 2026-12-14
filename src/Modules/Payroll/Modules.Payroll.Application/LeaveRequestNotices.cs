using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// Quién se entera de una solicitud (spec 2026-12-14). Elige los destinatarios con los puertos de Payroll y deja un mensaje por
/// destinatario en el outbox, dentro de la unidad de trabajo del caso de uso: no guarda. Sin destinatario no escribe nada y el caso
/// de uso sigue igual; si la búsqueda falla, falla el caso de uso, porque no hay cambio sin su aviso.
/// </summary>
public sealed class LeaveRequestNotices(
    IPayrollMemberDirectory members, IPayrollHrDirectory hr, ILeaveRequestNoticePublisher publisher)
{
    /// <summary>
    /// Una solicitud nueva avisa a cada aprobador (quien tiene <c>payroll.request.manage</c>) menos a quien la creó, que ya la conoce.
    /// </summary>
    public async Task SubmittedAsync(
        LeaveRequest request, Guid creatorSubjectId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var approvers = (await members.ListUserIdsWithPermissionAsync(
                request.TenantId, PayrollPermissions.RequestManage, cancellationToken))
            .Where(userId => userId != creatorSubjectId)
            .Distinct()
            .ToList();
        if (approvers.Count == 0)
        {
            return;
        }

        var names = await hr.ListEmployeeNamesAsync(request.TenantId, [request.EmployeeId], cancellationToken);
        if (names.Count == 0)
        {
            return;
        }

        var employee = names[0];
        var name = $"{employee.FirstName} {employee.LastName}";
        foreach (var approver in approvers)
        {
            publisher.AddSubmitted(new LeaveRequestSubmittedNotice(
                request.TenantId, approver, request.Id.Value, request.EmployeeId, name, request.StartDate, request.EndDate, now));
        }
    }
}
