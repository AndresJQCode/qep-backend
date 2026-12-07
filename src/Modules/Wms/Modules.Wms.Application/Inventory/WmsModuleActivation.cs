using Microsoft.Extensions.Logging;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Wms.Application;

/// <summary>
/// Tenancy → Wms (spec 2026-12-04, semilla inicial, §3.a): cuando a un tenant ya creado se le prende <c>wms</c>, recibe su bodega
/// principal (código <c>PRINCIPAL</c>, nombre <c>Principal</c>) con las ubicaciones de nacimiento y <c>GENERAL</c>, el dueño
/// <c>Self</c> y las unidades de sistema. Es el mismo <see cref="PrincipalWarehouseProvisioner"/> del inventario básico, con su
/// candado por tenant, en una transacción propia: si la principal ya existe no hace nada, y si hay bodegas activas sin principal,
/// la más antigua pasa a serlo.
/// </summary>
/// <remarks>
/// Lo llaman los dos caminos que prenden módulos, después de su commit (<see cref="ITenantModulesActivated"/>). Un fallo se
/// registra como <c>Error</c> y no sube: el módulo ya quedó prendido, y el aprovisionamiento perezoso del primer evento de
/// inventario es la reparación. La única excepción que sube es la cancelación que pidió quien llama.
/// </remarks>
public sealed partial class WmsModuleActivation(
    PrincipalWarehouseProvisioner principal,
    IEquipmentTypeSeeds equipmentTypeSeeds,
    IWmsUnitOfWork unitOfWork,
    ILogger<WmsModuleActivation> logger)
    : ITenantModulesActivated
{
    public async Task OnActivatedAsync(
        TenantId tenantId,
        IReadOnlyList<TenantModuleKey> keys,
        CancellationToken cancellationToken)
    {
        if (!keys.Contains(TenantModuleKeys.Wms))
        {
            return;
        }

        try
        {
            // El candado de la principal es de transacción: sin ésta, EnsureAsync no puede tomarlo. Guardar la confirma.
            await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
            await principal.EnsureAsync(tenantId.Value, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // El scope es el de la petición del operador: lo rastreado no puede quedar para otro SaveChanges.
            unitOfWork.DiscardPendingChanges();
            LogSeedFailed(logger, tenantId.Value, exception);
        }

        // Spec 2026-12-07 §3.2: los tipos de equipo, aparte de la principal: el fallo de una semilla no deshace la otra. La
        // reparación es la primera llamada a cualquiera de las rutas de tipos (P-8).
        try
        {
            await equipmentTypeSeeds.EnsureAsync(tenantId.Value, cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogEquipmentSeedFailed(logger, tenantId.Value, exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The equipment types of tenant {TenantId} were not seeded when wms was turned on. The first call to the equipment "
            + "type routes seeds them.")]
    private static partial void LogEquipmentSeedFailed(ILogger logger, Guid tenantId, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The principal warehouse of tenant {TenantId} was not seeded when wms was turned on. The first inventory event "
            + "provisions it.")]
    private static partial void LogSeedFailed(ILogger logger, Guid tenantId, Exception exception);
}
