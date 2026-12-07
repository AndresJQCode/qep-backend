using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record DiscardRelocationProposalCommand(Guid TenantId, Guid WarehouseId, Guid ProposalId) : ICommand<RelocationProposalDto>;

/// <summary>
/// <c>POST /warehouses/{warehouseId}/relocation-proposals/{id}/discard</c> (spec 2026-12-07 §6.12). Orden: permiso → bodega del tenant
/// (403) → membresía → candado <c>relocation-proposal</c> (el mismo de aprobar) → la propuesta (404) → descartar. Se descartan un
/// borrador y una vencida. Sin <c>Idempotency-Key</c> (contrato): repetir es 409 <c>already_resolved</c>, que la pantalla trata como
/// hecho.
/// </summary>
public sealed class DiscardRelocationProposalHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    IRelocationProposalRepository proposals,
    RelocationComposer composer,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<DiscardRelocationProposalCommand, RelocationProposalDto>
{
    public async Task<RelocationProposalDto> HandleAsync(DiscardRelocationProposalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.IntelligenceManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"relocation-proposal:{command.ProposalId:N}", cancellationToken);

        var proposal = await proposals.FindAsync(command.TenantId, command.WarehouseId, command.ProposalId, cancellationToken)
            ?? throw RelocationFailures.NotFound();
        if (proposal.Status is RelocationProposalStatus.Approved or RelocationProposalStatus.Discarded)
        {
            throw RelocationFailures.AlreadyResolved();
        }

        var previousStatus = proposal.Status;
        var now = clock.UtcNow;
        proposal.Discard(member, now);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            RelocationAudit.Discarded,
            RelocationAudit.Resource,
            proposal.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["warehouseId"] = command.WarehouseId.ToString(),
                ["previousStatus"] = previousStatus.ToString(),
            },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await composer.ComposeAsync(proposal, proposal.Status, cancellationToken);
    }
}
