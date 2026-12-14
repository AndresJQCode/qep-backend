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

    public async Task<(IReadOnlyList<LeaveRequest> Items, int Total)> SearchAsync(
        LeaveRequestSearch search, CancellationToken cancellationToken)
    {
        var matching = dbContext.LeaveRequests
            .AsNoTracking()
            .Where(request => request.TenantId == search.TenantId && search.Statuses.Contains(request.Status));
        var total = await matching.CountAsync(cancellationToken);

        var ordered = search.OldestFirst
            ? matching.OrderBy(request => request.CreatedAt).ThenBy(request => request.Id)
            : matching.OrderByDescending(request => request.UpdatedAt).ThenBy(request => request.Id);
        // En long: page no tiene tope y el producto en int se desborda a un OFFSET negativo.
        var skip = (long)(search.Page - 1) * search.PageSize;
        var items = await ordered
            .Skip((int)Math.Min(skip, int.MaxValue))
            .Take(search.PageSize)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyDictionary<LeaveRequestStatus, int>> CountByStatusAsync(
        Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.LeaveRequests
            .Where(request => request.TenantId == tenantId)
            .GroupBy(request => request.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Status, row => row.Count, cancellationToken);

    public async Task<IReadOnlySet<Guid>> FindNamedAttachmentsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken)
    {
        var named = await dbContext.LeaveRequests
            .AsNoTracking()
            .Where(request => request.TenantId == tenantId
                && request.AttachmentFileId != null
                && fileIds.Contains(request.AttachmentFileId.Value))
            .Select(request => request.AttachmentFileId!.Value)
            .ToListAsync(cancellationToken);
        return named.ToHashSet();
    }

    public void Add(LeaveRequest request) => dbContext.LeaveRequests.Add(request);
}
