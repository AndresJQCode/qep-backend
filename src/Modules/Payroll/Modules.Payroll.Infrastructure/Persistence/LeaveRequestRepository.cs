using Microsoft.EntityFrameworkCore;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Infrastructure.Persistence;

internal sealed class LeaveRequestRepository(PayrollDbContext dbContext) : ILeaveRequestRepository
{
    public Task<LeaveRequest?> FindAsync(Guid tenantId, LeaveRequestId id, CancellationToken cancellationToken) =>
        dbContext.LeaveRequests.SingleOrDefaultAsync(
            request => request.TenantId == tenantId && request.Id == id, cancellationToken);

    public async Task<IReadOnlyList<LeaveRequest>> ListByEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
        await dbContext.LeaveRequests
            .AsNoTracking()
            .Where(request => request.TenantId == tenantId && request.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

    public void Add(LeaveRequest request) => dbContext.LeaveRequests.Add(request);
}
