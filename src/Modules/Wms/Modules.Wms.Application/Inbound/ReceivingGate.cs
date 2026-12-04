using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Domain;

namespace Modules.Wms.Application;

/// <summary>
/// La compuerta del apagado de la recepción (spec T3a §12 B1): la recepción está encendida cuando la fila de <c>wms.settings</c> del
/// tenant lo dice <b>y</b> el tenant tiene el módulo <c>wms</c>. Sin fila, apagada. Se usa <see cref="ITenantModules"/> y no
/// <c>TenantModuleGuard</c>, que deja pasar a un tenant sin fila (§12 I9). Toda escritura de recepción la llama después de validar
/// permiso: un 403 sigue siendo 403.
/// </summary>
public sealed class ReceivingGate(IWmsSettingsRepository settings, ITenantModules modules)
{
    /// <summary>La clave del candado de tenant que comparten apagar la recepción (<c>PUT /settings/receiving</c>) y abrir un documento de
    /// entrada: serializa «cuento los documentos abiertos» con «creo uno». Va con <c>IWmsUnitOfWork.LockAsync</c>.</summary>
    public static string ToggleLockKey(Guid tenantId) => $"receiving-toggle:{tenantId:N}";

    public async Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await settings.FindAsync(tenantId, cancellationToken);
        if (row is not { ReceivingEnabled: true })
        {
            return false;
        }

        return (await modules.FindAsync(tenantId, cancellationToken))?.IsEnabled(TenantModuleKeys.Wms) == true;
    }

    public async Task EnsureEnabledAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (!await IsEnabledAsync(tenantId, cancellationToken))
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundReceivingDisabled, "La recepción con el WMS no está activa para esta empresa.");
        }
    }
}
