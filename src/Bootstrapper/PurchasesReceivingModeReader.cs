using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Wms → Purchases (puerto <see cref="IReceivingModeReader"/>), sólo lectura. Compras no referencia al WMS, así que el composition
/// root lee <c>wms.settings (tenant_id, receiving_enabled)</c> por nombre de columna sobre la conexión del
/// <see cref="PurchasesDbContext"/>: renombrarlas compila y deja pasar la recepción manual (lo amarra
/// <c>ReceivingModeReaderTests</c>). Sin fila, apagado. Devuelve falso si el módulo <c>wms</c> del tenant está apagado (spec T3a §12 I9):
/// una fila vieja no puede bloquear la recepción manual de un tenant que ya no tiene el WMS.
/// </summary>
internal sealed class PurchasesReceivingModeReader(PurchasesDbContext purchases, ITenantModules modules) : IReceivingModeReader
{
    public async Task<bool> IsReceivingEnabledAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var enabled = await purchases.Database
            .SqlQuery<bool>($"SELECT receiving_enabled AS \"Value\" FROM wms.settings WHERE tenant_id = {tenantId}")
            .ToListAsync(cancellationToken);
        if (enabled.Count == 0 || !enabled[0])
        {
            return false;
        }

        return (await modules.FindAsync(tenantId, cancellationToken))?.IsEnabled(TenantModuleKeys.Wms) == true;
    }
}
