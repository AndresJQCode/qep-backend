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

        var status = proposal.Status;
        if (status == RelocationProposalStatus.Draft)
        {
            var layout = await layouts.GetLayoutAsync(query.TenantId, query.WarehouseId, cancellationToken);
            var active = await profiles.FindActiveAsync(query.TenantId, query.WarehouseId, cancellationToken);
            status = proposal.EffectiveStatus(clock.UtcNow, layout.Version, active?.Number);
        }

        return await composer.ComposeAsync(proposal, status, cancellationToken);
    }
}
