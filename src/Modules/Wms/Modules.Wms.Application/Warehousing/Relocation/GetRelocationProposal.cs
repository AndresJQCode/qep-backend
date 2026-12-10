using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record GetRelocationProposalQuery(Guid TenantId, Guid WarehouseId, Guid ProposalId) : IQuery<RelocationProposalDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/relocation-proposals/{id}</c>. Orden: permiso → bodega del tenant (403) → la propuesta de
/// <b>esa</b> bodega (404 <c>proposal_not_found</c>) → estado efectivo. Un borrador vencido, o con el plano o el perfil cambiados,
/// sale <c>Stale</c> sin escribir nada (§6.10); el inventario sólo lo revisa la aprobación.
/// </summary>
public sealed class GetRelocationProposalHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IRelocationProposalRepository proposals,
    IWarehouseLayoutReadStore layouts,
    IOperatingProfileRepository profiles,
    RelocationComposer composer,
    IClock clock)
    : IQueryHandler<GetRelocationProposalQuery, RelocationProposalDto>
{
    public async Task<RelocationProposalDto> HandleAsync(GetRelocationProposalQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var proposal = await proposals.FindUntrackedAsync(query.TenantId, query.WarehouseId, query.ProposalId, cancellationToken)
            ?? throw RelocationFailures.NotFound();

        var status = await RelocationEffectiveStatus.OfAsync(proposal, layouts, profiles, clock.UtcNow, cancellationToken);
        return await composer.ComposeAsync(proposal, status, cancellationToken);
    }
}

/// <summary>El estado que se muestra (§6.10), para el <c>GET</c> y para la explicación de la IA. Sólo un borrador puede salir
/// <c>Stale</c>, y no se escribe nada.</summary>
internal static class RelocationEffectiveStatus
{
    public static async Task<RelocationProposalStatus> OfAsync(
        RelocationProposal proposal,
        IWarehouseLayoutReadStore layouts,
        IOperatingProfileRepository profiles,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (proposal.Status != RelocationProposalStatus.Draft)
        {
            return proposal.Status;
        }

        var layout = await layouts.GetLayoutAsync(proposal.TenantId, proposal.WarehouseId, cancellationToken);
        var active = await profiles.FindActiveAsync(proposal.TenantId, proposal.WarehouseId, cancellationToken);
        return proposal.EffectiveStatus(now, layout.Version, active?.Number);
    }
}
