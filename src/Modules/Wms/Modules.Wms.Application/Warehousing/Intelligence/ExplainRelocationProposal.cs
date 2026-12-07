using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record ExplainRelocationProposalCommand(Guid TenantId, Guid WarehouseId, Guid ProposalId)
    : ICommand<RelocationExplanationDto>;

/// <summary>
/// <c>POST /warehouses/{warehouseId}/relocation-proposals/{id}/explanation</c> (spec 2026-12-07 de la IA §6.8). Orden: permiso →
/// bodega del tenant (403) → membresía → la propuesta de <b>esa</b> bodega (404) → disponibilidad (422) → la misma respuesta del
/// <c>GET</c>, con el estado efectivo → resumen → llamada. Cualquier estado se puede explicar y la propuesta <b>no cambia</b>
/// (DV-14): la ruta es de lectura y lo que sale queda en el registro.
/// </summary>
public sealed class ExplainRelocationProposalHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    IRelocationProposalRepository proposals,
    IWarehouseLayoutReadStore layouts,
    IOperatingProfileRepository profiles,
    RelocationComposer composer,
    IntelligenceAiRunner runner,
    IClock clock)
    : ICommandHandler<ExplainRelocationProposalCommand, RelocationExplanationDto>
{
    public async Task<RelocationExplanationDto> HandleAsync(
        ExplainRelocationProposalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.IntelligenceRead, warehouseId: command.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        var proposal = await proposals.FindUntrackedAsync(
            command.TenantId, command.WarehouseId, command.ProposalId, cancellationToken)
            ?? throw RelocationFailures.NotFound();
        await runner.EnsureAvailableAsync(command.TenantId, cancellationToken);

        var status = await RelocationEffectiveStatus.OfAsync(proposal, layouts, profiles, clock.UtcNow, cancellationToken);
        var dto = await composer.ComposeAsync(proposal, status, cancellationToken);
        var brief = IntelligenceBrief.ForProposal(dto, proposal.LayoutVersion);
        return await runner.RunAsync(
            new IntelligenceAiCall<RelocationExplanationDto>(
                command.TenantId,
                command.WarehouseId,
                member,
                IntelligenceAiKind.Explanation,
                Question: null,
                proposal.Id,
                IntelligenceAiPrompts.ExplanationPurpose,
                IntelligenceAiPrompts.Explanation,
                brief.InputJson,
                IntelligenceAiSchemas.Explanation,
                json => IntelligenceAiAnswers.TryParseExplanation(json, brief),
                (answer, id) => answer with { AiRequestId = id }),
            cancellationToken);
    }
}
