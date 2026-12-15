using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Mis solicitudes: el saldo por compañía y las solicitudes del empleado. Lo comparten la lectura y las escrituras.</summary>
public sealed class MyRequestsComposer(
    VacationBalanceComposer balanceComposer,
    ILeaveRequestRepository leaveRequests,
    PayrollCompanies companies)
{
    public async Task<MyRequestsDto> ComposeAsync(
        Guid tenantId, HrEmployeeContracts employee, DateOnly today, CancellationToken cancellationToken)
    {
        var balances = await balanceComposer.ComposeAsync(tenantId, employee, today, cancellationToken);
        var names = balances.ToDictionary(balance => balance.CompanyId, balance => balance.CompanyName);
        var saved = await leaveRequests.ListByEmployeeAsync(tenantId, employee.EmployeeId, cancellationToken);

        var requests = new List<LeaveRequestDto>(saved.Count);
        foreach (var request in saved.OrderByDescending(item => item.StartDate).ThenByDescending(item => item.CreatedAt))
        {
            // Una compañía donde ya no tiene contrato que cause saldo no está en los saldos.
            if (!names.TryGetValue(request.CompanyId, out var companyName))
            {
                companyName = (await companies.RequireAsync(tenantId, request.CompanyId, cancellationToken)).Name;
                names[request.CompanyId] = companyName;
            }

            requests.Add(ToDto(request, companyName));
        }

        return new MyRequestsDto(employee.EmployeeId, balances, requests);
    }

    private static LeaveRequestDto ToDto(LeaveRequest request, string companyName) =>
        new(
            request.Id.Value,
            request.Type.ToString(),
            request.Status.ToString(),
            request.CompanyId,
            companyName,
            request.StartDate,
            request.EndDate,
            request.Days,
            request.CompensatedDays,
            request.Notes,
            request.RejectionReason,
            HasAttachment: request.AttachmentFileId is not null,
            request.AttachmentFileName,
            request.IsExtension,
            request.ExceedsBalance,
            request.CreatedAt,
            request.Version,
            new LeaveRequestCanDto(request.Status == LeaveRequestStatus.Pending));
}
