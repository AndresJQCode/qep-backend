using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Qep.Testing;

/// <summary>
/// Apagar y prender un módulo de una empresa en las pruebas de integración, una sola vez para todas (tarjeta 623). Escribe la fila
/// directo y comprueba por <see cref="ITenantModules"/> que quedó como se pidió: un <c>UPDATE</c> que no toca ninguna fila dejaría la
/// prueba en verde sin probar nada.
/// </summary>
internal static class TenantModuleTestSupport
{
    public static Task TurnModuleOffAsync(IServiceProvider services, Guid tenantId, TenantModuleKey key) =>
        SetModuleAsync(services, tenantId, key, enabled: false);

    public static Task TurnModuleOnAsync(IServiceProvider services, Guid tenantId, TenantModuleKey key) =>
        SetModuleAsync(services, tenantId, key, enabled: true);

    private static async Task SetModuleAsync(IServiceProvider services, Guid tenantId, TenantModuleKey key, bool enabled)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using (var scope = services.CreateAsyncScope())
        {
            var status = enabled ? "active" : "inactive";
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE tenancy.tenant_modules SET status = {status}, status_changed_at = now()
                WHERE tenant_id = {tenantId} AND module_key = {key.Value}
                """,
                cancellationToken);
        }

        // En un scope nuevo: el puerto memoiza dentro del scope.
        await using var check = services.CreateAsyncScope();
        var modules = await check.ServiceProvider.GetRequiredService<ITenantModules>().FindAsync(tenantId, cancellationToken);
        Assert.Equal(enabled, modules!.IsEnabled(key));
    }
}
