using BuildingBlocks.Application;
using Modules.Siigo.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Siigo.UnitTests;

// Tarjeta 511: las rutas /siigo que quedan son las de configuración. Piden el permiso invoicing.settings.manage y el módulo invoicing.
// El permiso y las claves de módulo se escriben literales, como los lee la base.
public sealed class SiigoAuthorizationTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Fact]
    public async Task TheInvoicingPermissionAndModulePass()
    {
        var context = new Context(Tenant, "invoicing.settings.manage");

        await SiigoAuthorization.EnsureAsync(context, AllModules(), Tenant, SiigoPermissions.SettingsManage, CancellationToken.None);
    }

    [Fact]
    public async Task WithTheModuleOffItIsNotEnabled()
    {
        var context = new Context(Tenant, "invoicing.settings.manage");
        var modules = new Modules(TenantModuleSet.FromStored(TenantModuleKeys.All.Where(key => key.Value != "invoicing")));

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            SiigoAuthorization.EnsureAsync(context, modules, Tenant, SiigoPermissions.SettingsManage, CancellationToken.None));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
    }

    [Theory]
    [InlineData("siigo.settings.manage")]
    [InlineData("invoicing.invoice.issue")]
    public async Task AnotherPermissionIs403(string permission)
    {
        var context = new Context(Tenant, permission);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            SiigoAuthorization.EnsureAsync(context, AllModules(), Tenant, SiigoPermissions.SettingsManage, CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
    }

    [Fact]
    public async Task AnotherTenantIsDenied()
    {
        var context = new Context(Guid.CreateVersion7(), "invoicing.settings.manage");

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            SiigoAuthorization.EnsureAsync(context, AllModules(), Tenant, SiigoPermissions.SettingsManage, CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
    }

    private static Modules AllModules() => new(TenantModuleSet.FromStored(TenantModuleKeys.All));

    private sealed class Context(Guid tenantId, params string[] permissions) : IExecutionContext
    {
        public Guid SubjectId { get; } = Guid.CreateVersion7();

        public TenantId TenantId { get; } = new(tenantId);

        public bool HasPermission(string permission) => permissions.Contains(permission);
    }

    private sealed class Modules(TenantModuleSet? set) : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(set);
    }
}
