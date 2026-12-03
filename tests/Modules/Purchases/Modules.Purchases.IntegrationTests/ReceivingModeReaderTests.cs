using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Tenancy.Domain;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// El adaptador de Bootstrapper que le dice a Compras si el tenant recibe con el WMS (spec T3a §5.6.1, §12 I9). Lee
/// <c>wms.settings (tenant_id, receiving_enabled)</c> por nombre de columna: se resuelve el puerto del contenedor real, contra el
/// esquema migrado, para que renombrar una columna rompa acá y no deje pasar la recepción manual en producción.
/// </summary>
public sealed class ReceivingModeReaderTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<bool> IsEnabledAsync(Guid tenantId)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IReceivingModeReader>().IsReceivingEnabledAsync(tenantId, Ct);
    }

    private Task SetSwitchAsync(Guid tenantId, bool enabled) =>
        ExecuteAsync(
            host.Factory,
            $"INSERT INTO wms.settings (tenant_id, receiving_enabled, version, updated_at) VALUES ({tenantId}, {enabled}, 1, now())");

    [Fact]
    public async Task TheRealAdapterReadsTheMigratedWmsSettings()
    {
        var on = await NewTenantAsync(host.Factory);
        var off = await NewTenantAsync(host.Factory);
        var withoutRow = await NewTenantAsync(host.Factory);
        var moduleOff = await NewTenantAsync(host.Factory, TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Wms));
        await SetSwitchAsync(on.TenantId, true);
        await SetSwitchAsync(off.TenantId, false);
        await SetSwitchAsync(moduleOff.TenantId, true);

        Assert.True(await IsEnabledAsync(on.TenantId));
        Assert.False(await IsEnabledAsync(off.TenantId));
        // Sin fila, todo apagado.
        Assert.False(await IsEnabledAsync(withoutRow.TenantId));
        // El módulo apagado manda aunque la fila diga que sí (§12 I9).
        Assert.False(await IsEnabledAsync(moduleOff.TenantId));
    }
}
