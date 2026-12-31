using Modules.Pos.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// El nombre del cajero se congela en la caja y sale impreso en el ticket, así que es de cara al cliente: sólo el nombre de la
/// membresía, nunca el correo (decisión del owner, 2026-12-13; regla de <see cref="MemberDisplayName"/>).
/// </summary>
internal sealed class PosCashierLookup(IMembershipRepository memberships) : IPosCashierLookup
{
    private const string CashierFallbackName = "Cajero";
    private const string WaiterFallbackName = "Mesero";

    public Task<string?> FindNameAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken) =>
        FindAsync(tenantId, membershipId, CashierFallbackName, cancellationToken);

    public Task<string?> FindWaiterNameAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken) =>
        FindAsync(tenantId, membershipId, WaiterFallbackName, cancellationToken);

    private async Task<string?> FindAsync(
        Guid tenantId, Guid membershipId, string fallbackName, CancellationToken cancellationToken)
    {
        var scoped = await memberships.ListByIdsAsync(
            new TenantId(tenantId), [new MembershipId(membershipId)], cancellationToken);
        var membership = scoped.SingleOrDefault();
        // Una membresía del tenant nunca devuelve null: el handler congelaría el GUID como nombre en la
        // caja, el ticket o la cuenta de mesa. Sin nombre, una etiqueta legible.
        return membership is null ? null : MemberDisplayName.ForCustomer(membership.DisplayName, fallbackName);
    }
}
