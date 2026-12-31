using Microsoft.EntityFrameworkCore;
using Modules.Identity.Domain;
using Modules.Identity.Infrastructure.Persistence;
using Modules.Notifications.Application;

namespace Bootstrapper;

/// <summary>
/// Spec 989: which sessions of the push devices are revoked. A session counts as live only with a row and no <c>RevokedAt</c>: a deleted row
/// (the orphan cleanup) is revoked too. Expiry and inactivity are not asked: only a revocation cuts the pushes.
/// </summary>
internal sealed class PushDeviceSessions(IdentityDbContext identity) : IPushDeviceSessions
{
    public async Task<IReadOnlySet<Guid>> FindRevokedAsync(
        IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        if (sessionIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        // La lista va con el tipo del id para que EF aplique la conversión, como UserRepository.ListByIdsAsync.
        var ids = sessionIds.Select(id => new SessionId(id)).ToList();
        var live = await identity.Sessions.AsNoTracking()
            .Where(session => ids.Contains(session.Id) && session.RevokedAt == null)
            .Select(session => session.Id)
            .ToListAsync(cancellationToken);
        var revoked = sessionIds.ToHashSet();
        revoked.ExceptWith(live.Select(id => id.Value));
        return revoked;
    }
}
