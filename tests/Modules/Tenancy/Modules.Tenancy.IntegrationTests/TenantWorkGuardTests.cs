using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Las dos preguntas que un worker periódico hace antes de trabajar con la empresa de un tenant (tarjeta 594), contra PostgreSQL: la
/// eliminación pedida y el módulo prendido. Sin caché entre scopes: un cambio se ve en la pasada siguiente.
/// </summary>
public sealed class TenantWorkGuardTests(SharedTenancyHost host) : IClassFixture<SharedTenancyHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ARequestedDeletionIsSeenAtOnce()
    {
        var factory = host.Factory();
        var tenantId = await RoleTemplateTestSupport.InsertTenantAsync(factory, [TenantModuleKeys.Catalog]);
        await using var scope = factory.Services.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<ITenantWorkGuard>();

        Assert.False(await guard.IsDeletionRequestedAsync(tenantId, Ct));

        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, tenantId);

        // La misma instancia, sin caché: una ventana de segundos es justo la que el worker escribiría.
        Assert.True(await guard.IsDeletionRequestedAsync(tenantId, Ct));
    }

    [Fact]
    public async Task AModuleTurnedOffIsNotEnabled()
    {
        var factory = host.Factory();
        var tenantId = await RoleTemplateTestSupport.InsertTenantAsync(factory, [TenantModuleKeys.Catalog]);
        await using var scope = factory.Services.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<ITenantWorkGuard>();

        Assert.True(await guard.IsModuleEnabledAsync(tenantId, TenantModuleKeys.Catalog.Value, Ct));
        // Un módulo que el tenant nunca tuvo tampoco está efectivo.
        Assert.False(await guard.IsModuleEnabledAsync(tenantId, TenantModuleKeys.Messaging.Value, Ct));

        await using (var change = factory.Services.CreateAsyncScope())
        {
            var rows = await change.ServiceProvider.GetRequiredService<ITenantModuleRepository>()
                .ListByTenantAsync(new TenantId(tenantId), Ct);
            rows.Single(row => row.ModuleKey == TenantModuleKeys.Catalog).Deactivate(DateTimeOffset.UtcNow);
            await change.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
        }

        // TenantModules memoiza dentro de su scope (una pasada pregunta una vez por tenant); sin caché entre scopes, y TenantSweep abre uno
        // por tenant y por pasada.
        await using var next = factory.Services.CreateAsyncScope();
        Assert.False(await next.ServiceProvider.GetRequiredService<ITenantWorkGuard>()
            .IsModuleEnabledAsync(tenantId, TenantModuleKeys.Catalog.Value, Ct));
    }

    [Fact]
    public async Task ATenantWithoutARowIsNotBlocked()
    {
        // El tenant que simula el stub de desarrollo no tiene fila en tenancy.tenants: no bloquea, igual que TenantModuleGuard.
        var factory = host.Factory();
        var tenantId = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<ITenantWorkGuard>();

        Assert.False(await guard.IsDeletionRequestedAsync(tenantId, Ct));
        Assert.True(await guard.IsModuleEnabledAsync(tenantId, TenantModuleKeys.Projects.Value, Ct));
    }
}
