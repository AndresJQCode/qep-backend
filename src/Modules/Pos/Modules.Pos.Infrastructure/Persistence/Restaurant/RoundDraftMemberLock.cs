using Modules.Pos.Domain;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

/// <summary>
/// Spec 980: el candado de borradores de un miembro, <c>pg_advisory_xact_lock(Namespace, hashtext(tenant_id:member_id))</c>. Serializa
/// contar sus intentos y anotar el nuevo: sin él, dos dictados a la vez pasaban los dos el tope. Se suelta con el commit o el rollback.
/// </summary>
internal static class RoundDraftMemberLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.RestaurantRoundDraft;

    public static string KeyFor(Guid tenantId, MemberId member) => $"{tenantId}:{member.Value}";
}
