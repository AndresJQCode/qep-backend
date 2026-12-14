using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Arma lo que ve quien revisa las solicitudes. Lo comparten las lecturas y las escrituras.</summary>
public sealed class LeaveRequestReviewComposer(IPayrollHrDirectory hr, PayrollCompanies companies)
{
    /// <param name="callerEmployeeId">La ficha de quien llama, nula sin ficha: decide <c>can.approve</c>.</param>
    public async Task<IReadOnlyList<LeaveRequestInboxItemDto>> ItemsAsync(
        Guid tenantId, IReadOnlyList<LeaveRequest> requests, Guid? callerEmployeeId, CancellationToken cancellationToken)
    {
        var names = await EmployeeNamesAsync(tenantId, requests.Select(request => request.EmployeeId), cancellationToken);
        var companyNames = new Dictionary<Guid, string>();
        var items = new List<LeaveRequestInboxItemDto>(requests.Count);
        foreach (var request in requests)
        {
            if (!companyNames.TryGetValue(request.CompanyId, out var companyName))
            {
                companyName = (await companies.RequireAsync(tenantId, request.CompanyId, cancellationToken)).Name;
                companyNames[request.CompanyId] = companyName;
            }

            items.Add(new LeaveRequestInboxItemDto(
                request.Id.Value,
                request.Type.ToString(),
                request.Status.ToString(),
                request.EmployeeId,
                names.GetValueOrDefault(request.EmployeeId, PeriodActors.NoName),
                request.CompanyId,
                companyName,
                request.StartDate,
                request.EndDate,
                request.Days,
                request.CreatedAt,
                request.ExceedsBalance,
                HasAttachment: false,
                request.Version,
                CanOf(request, callerEmployeeId)));
        }

        return items;
    }

    public static LeaveRequestInboxCountsDto CountsOf(IReadOnlyDictionary<LeaveRequestStatus, int> counts) =>
        new(
            counts.GetValueOrDefault(LeaveRequestStatus.Pending),
            counts.GetValueOrDefault(LeaveRequestStatus.Approved),
            counts.GetValueOrDefault(LeaveRequestStatus.Rejected),
            counts.GetValueOrDefault(LeaveRequestStatus.Cancelled) + counts.GetValueOrDefault(LeaveRequestStatus.Annulled));

    private static LeaveRequestReviewCanDto CanOf(LeaveRequest request, Guid? callerEmployeeId) =>
        new(
            request.CanBeApprovedBy(callerEmployeeId),
            request.Status == LeaveRequestStatus.Pending,
            request.Status == LeaveRequestStatus.Approved);

    private async Task<Dictionary<Guid, string>> EmployeeNamesAsync(
        Guid tenantId, IEnumerable<Guid> employeeIds, CancellationToken cancellationToken) =>
        (await hr.ListEmployeeNamesAsync(tenantId, employeeIds.Distinct().ToList(), cancellationToken))
            .ToDictionary(name => name.EmployeeId, name => $"{name.FirstName} {name.LastName}".Trim());
}
