using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

public interface IRoundDraftRequestRepository
{
    void Add(RoundDraftRequest request);

    /// <summary>Candado del miembro hasta el fin de la transacción; exige una abierta.</summary>
    Task LockMemberAsync(Guid tenantId, MemberId member, CancellationToken cancellationToken);

    Task<IReadOnlyList<DateTimeOffset>> ListMemberTimesAsync(
        Guid tenantId, MemberId member, DateTimeOffset since, CancellationToken cancellationToken);
}
