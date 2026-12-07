using System.Globalization;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record ActivateOperatingProfileVersionCommand(Guid TenantId, Guid WarehouseId, int Number) : ICommand<OperatingProfileDto>;

/// <summary>
/// <c>POST /warehouses/{warehouseId}/operating-profile/versions/{number}/activate</c> (spec 2026-12-07 §5.5). Orden: permiso → bodega del
/// tenant (403) → membresía → transacción y el mismo candado de guardar → la versión de <b>esta</b> bodega (404
/// <c>version_not_found</c>; el número de otra bodega tampoco aparece) → si ya está activa, se responde la lectura sin escribir ni
/// auditar (por eso la ruta no pide <c>Idempotency-Key</c>: repetirla es inocuo) → el diagnóstico del perfil guardado, que tolera ids
/// que ya no existen (422 <c>has_blocking_findings</c> sin escribir) y la estrategia contra la huella guardada (422
/// <c>strategy_required</c>/<c>strategy_stale</c>; la que ya está activa no corre ninguna de las dos) → reemplazar la activa y enviarlo antes de activar
/// (el índice parcial no le dice a EF en qué orden escribir) → auditar y guardar. No crea ni cambia tareas.
/// </summary>
public sealed class ActivateOperatingProfileVersionHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    OperatingProfileDiagnostician diagnostician,
    IOperatingProfileRepository versions,
    OperatingProfileComposer composer,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<ActivateOperatingProfileVersionCommand, OperatingProfileDto>
{
    public async Task<OperatingProfileDto> HandleAsync(ActivateOperatingProfileVersionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.IntelligenceManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        // Con el árbol de ubicaciones: lo mira el diagnóstico. Ajena o inexistente es 403, nunca 404.
        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"operating-profile:{command.WarehouseId:N}", cancellationToken);

        var version = await versions.FindAsync(command.TenantId, command.WarehouseId, command.Number, cancellationToken)
            ?? throw WmsNotFound.OperatingProfileVersion(command.Number);
        if (version.Status == OperatingProfileStatus.Active)
        {
            return await composer.ComposeAsync(command.TenantId, command.WarehouseId, cancellationToken);
        }

        await diagnostician.EnsureActivatableAsync(
            command.TenantId, warehouse, version.Profile, version.ProfileFingerprint, cancellationToken);

        var now = clock.UtcNow;
        var previous = await versions.FindActiveAsync(command.TenantId, command.WarehouseId, cancellationToken);
        if (previous is not null)
        {
            previous.Supersede(member, now);
            await unitOfWork.FlushAsync(cancellationToken);
        }

        version.Activate(member, now);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            OperatingProfileActivated,
            Resources.OperatingProfile,
            version.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["warehouseId"] = command.WarehouseId.ToString(),
                ["number"] = version.Number.ToString(CultureInfo.InvariantCulture),
                ["previousActiveNumber"] = previous?.Number.ToString(CultureInfo.InvariantCulture),
            },
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, command.WarehouseId, cancellationToken);
    }
}
