using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record RecommendRelocationCommand(Guid TenantId, Guid WarehouseId) : ICommand<RelocationRecommendationDto>;

/// <summary>
/// <c>POST /warehouses/{warehouseId}/relocation-proposals/recommendation</c> (spec 2026-12-07 de la IA §6.8). Orden: permiso → bodega
/// del tenant (403) → membresía → disponibilidad (422) → la foto (422 <c>no_layout</c>) → perfil activo (422, porque confirmar lo
/// exige: no se paga una recomendación que no se puede usar, DV-19) → resumen → llamada. No crea propuesta ni tareas: lo único que se
/// escribe es la fila del registro y su auditoría.
/// </summary>
public sealed class RecommendRelocationHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    RelocationSnapshotLoader loader,
    IntelligenceAiRunner runner,
    IClock clock)
    : ICommandHandler<RecommendRelocationCommand, RelocationRecommendationDto>
{
    public async Task<RelocationRecommendationDto> HandleAsync(
        RecommendRelocationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.IntelligenceManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        await runner.EnsureAvailableAsync(command.TenantId, cancellationToken);

        var snapshot = await loader.LoadAsync(command.TenantId, command.WarehouseId, clock.UtcNow, cancellationToken);
        if (snapshot.ProfileVersion is null)
        {
            throw RelocationFailures.NoActiveProfile();
        }

        var brief = IntelligenceBrief.ForWarehouse(snapshot);
        return await runner.RunAsync(
            new IntelligenceAiCall<RelocationRecommendationDto>(
                command.TenantId,
                command.WarehouseId,
                member,
                IntelligenceAiKind.Recommendation,
                Question: null,
                ProposalId: null,
                IntelligenceAiPrompts.RecommendationPurpose,
                IntelligenceAiPrompts.Recommendation,
                brief.InputJson,
                IntelligenceAiSchemas.Recommendation,
                json => IntelligenceAiAnswers.TryParseRecommendation(json, brief),
                (dto, id) => dto with { AiRequestId = id }),
            cancellationToken);
    }
}
