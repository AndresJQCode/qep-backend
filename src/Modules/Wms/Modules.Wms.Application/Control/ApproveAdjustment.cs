using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record ApproveAdjustmentCommand(Guid TenantId, Guid AdjustmentId, long Version) : ICommand<AdjustmentDto>;

/// <summary>Aprobar no toca el ledger: basta la versión como token optimista (dos aprobaciones, o una aprobación contra un rechazo,
/// dejan una sola ganadora y la otra recibe 412).</summary>
public sealed class ApproveAdjustmentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IAdjustmentRepository adjustments,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    AdjustmentDtoComposer composer,
    IIncidentRepository incidents,
    WmsCaller caller,
    CountVarianceFreshness freshness,
    IRfidCountRepository rfidCounts)
    : ICommandHandler<ApproveAdjustmentCommand, AdjustmentDto>
{
    public async Task<AdjustmentDto> HandleAsync(ApproveAdjustmentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.AdjustmentApprove, ct: cancellationToken);

        var adjustment = await adjustments.GetAsync(command.TenantId, command.AdjustmentId, cancellationToken)
            ?? throw WmsNotFound.Adjustment(command.AdjustmentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.AdjustmentApprove, adjustment.OwnerId.Value, adjustment.WarehouseId.Value, cancellationToken);
        WmsVersions.Ensure(adjustment.Version, command.Version);

        // Un ajuste que propuso un conteo no lo aprueba quien contó ni quien reportó el faltante (DA-17, DA-47). Se comparan
        // membresías (WmsCaller), nunca SubjectId. Sin novedad detrás, el ajuste se aprueba como siempre y no pide membresía.
        // G-5: el ajuste guarda la membresía de quien aprueba, así que siempre se pide (sin membresía activa, 403).
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        var variance = await incidents.FindByAdjustmentAsync(command.TenantId, adjustment.Id, cancellationToken);
        if (variance is not null)
        {
            // Los reportantes salen de toda novedad que el Count de origen verificaba, sin mirar su estado ni su padre.
            var reporters = variance.SourceTaskId is { } countTaskId
                ? await incidents.ListReportersVerifiedByAsync(command.TenantId, countTaskId, cancellationToken)
                : [];
            // Un conteo por RFID que encuentra la misma diferencia reutiliza el ajuste: quien lo envió también contó.
            var counters = await rfidCounts.ListCountersOfAdjustmentAsync(command.TenantId, adjustment.Id, cancellationToken);
            // Y quien dejó o reutilizó por RFID el Count del que salió provocó la diferencia, la haya contado él u otra persona.
            var requesters = variance.SourceTaskId is { } sourceTaskId
                ? await rfidCounts.ListCountersOfTaskAsync(command.TenantId, sourceTaskId, cancellationToken)
                : [];
            variance.EnsureNotInvolvedInApproval(member, [.. reporters, .. counters, .. requesters]);
        }

        var now = clock.UtcNow;

        // Un ajuste de conteo se abre con transacción: si el saldo cambió desde el conteo, el rechazo automático numera y bloquea.
        await using var transaction = variance is null ? null : await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (variance is not null)
        {
            await freshness.EnsureFreshAsync(adjustment, variance, now, cancellationToken);
        }

        adjustment.Approve(member, now);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            AdjustmentApproved,
            Resources.Adjustment,
            adjustment.Id.ToString(),
            new Dictionary<string, string?> { ["ownerId"] = adjustment.OwnerId.Value.ToString(), ["number"] = adjustment.Number },
            now);

        var dto = await composer.ComposeAsync(adjustment, null, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}
