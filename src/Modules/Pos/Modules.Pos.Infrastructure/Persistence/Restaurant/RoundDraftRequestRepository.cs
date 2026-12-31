using Microsoft.EntityFrameworkCore;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

internal sealed class RoundDraftRequestRepository(PosDbContext dbContext) : IRoundDraftRequestRepository
{
    public void Add(RoundDraftRequest request) => dbContext.RoundDraftRequests.Add(request);

    public Task LockMemberAsync(Guid tenantId, MemberId member, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The member lock needs an open transaction.");
        }

        var key = RoundDraftMemberLock.KeyFor(tenantId, member);
        return dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({RoundDraftMemberLock.Namespace}, hashtext({key}))", cancellationToken);
    }

    public async Task<IReadOnlyList<DateTimeOffset>> ListMemberTimesAsync(
        Guid tenantId, MemberId member, DateTimeOffset since, CancellationToken cancellationToken) =>
        await dbContext.RoundDraftRequests
            .Where(request => request.TenantId == tenantId && request.MemberId == member && request.CreatedAt > since)
            .Select(request => request.CreatedAt)
            .ToListAsync(cancellationToken);
}
