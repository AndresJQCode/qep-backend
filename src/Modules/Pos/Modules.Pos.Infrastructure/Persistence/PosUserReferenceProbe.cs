using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Infrastructure.Persistence;

/// <summary>
/// Una venta es historia: el cajero no se borra mientras tenga una (spec, «Retención de
/// usuarios»). Copia de QuotationUserReferenceProbe.
/// </summary>
internal sealed class PosUserReferenceProbe(
    PosDbContext dbContext,
    IMembershipDirectory membershipDirectory) : IUserReferenceProbe
{
    public string Source => "pos";

    public async Task<bool> HasReferencesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var membershipIds = await membershipDirectory.ListMembershipIdsByUserAsync(userId, cancellationToken);

        foreach (var membershipId in membershipIds)
        {
            var member = new MemberId(membershipId);
            if (await dbContext.CashSessions.AnyAsync(session => session.CashierId == member, cancellationToken)
                || await dbContext.Sales.IgnoreAutoIncludes().AnyAsync(
                    sale => sale.CashierId == member || sale.VoidedBy == member, cancellationToken)
                // Spec 905: la cuenta de mesa también es historia de quien la atendió o la liberó.
                || await dbContext.TableChecks.AnyAsync(
                    check => check.WaiterId == member || check.ClosedBy == member, cancellationToken)
                // Specs 907 y 909: quien envió una comanda, canceló un plato o lo marcó listo o entregado.
                || await dbContext.Set<KitchenRound>().AnyAsync(round => round.WaiterId == member, cancellationToken)
                || await dbContext.Set<CheckItem>().AnyAsync(
                    item => item.CancelledBy == member || item.ReadyBy == member || item.ServedBy == member,
                    cancellationToken)
                // Spec 980: quien dictó una comanda a la IA.
                || await dbContext.RoundDraftRequests.AnyAsync(request => request.MemberId == member, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }
}
