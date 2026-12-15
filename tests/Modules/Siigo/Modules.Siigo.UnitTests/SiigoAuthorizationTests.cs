using BuildingBlocks.Application;
using Modules.Siigo.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Siigo.UnitTests;

// Spec 2026-12-15 (facturación electrónica), CA-2: hasta que se retire lo viejo, toda ruta /siigo acepta el permiso de Siigo o su
// equivalente de Invoicing, y el módulo siigo o el módulo invoicing. Los permisos y las claves de módulo se escriben literales, como
// los lee la base: así la prueba no repite la tabla de equivalencias del código.
public sealed class SiigoAuthorizationTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static readonly string[] AllPermissions =
    [
        "siigo.settings.manage", "siigo.invoice.issue", "siigo.calls.read",
        "invoicing.settings.manage", "invoicing.invoice.issue", "invoicing.calls.read",
    ];

    [Theory]
    [InlineData("siigo.settings.manage", "invoicing.settings.manage")]
    [InlineData("siigo.invoice.issue", "invoicing.invoice.issue")]
    [InlineData("siigo.calls.read", "invoicing.calls.read")]
    public async Task OnlyTheNewPermissionPasses(string siigoPermission, string invoicingPermission)
    {
        var context = new Context(Tenant, invoicingPermission);

        await SiigoAuthorization.EnsureAsync(context, AllModules(), Tenant, siigoPermission, CancellationToken.None);
    }

    [Theory]
    [InlineData("siigo.settings.manage")]
    [InlineData("siigo.invoice.issue")]
    [InlineData("siigo.calls.read")]
    public async Task OnlyTheOldPermissionStillPasses(string siigoPermission)
    {
        var context = new Context(Tenant, siigoPermission);

        await SiigoAuthorization.EnsureAsync(context, AllModules(), Tenant, siigoPermission, CancellationToken.None);
    }

    [Fact]
    public async Task OnlyTheInvoicingModulePasses()
    {
        var context = new Context(Tenant, "siigo.settings.manage");
        var modules = new Modules(TenantModuleSet.FromStored(TenantModuleKeys.All.Where(key => key.Value != "siigo")));

        await SiigoAuthorization.EnsureAsync(context, modules, Tenant, "siigo.settings.manage", CancellationToken.None);
    }

    [Fact]
    public async Task OnlyTheSiigoModulePasses()
    {
        var context = new Context(Tenant, "siigo.settings.manage");
        var modules = new Modules(TenantModuleSet.FromStored(TenantModuleKeys.All.Where(key => key.Value != "invoicing")));

        await SiigoAuthorization.EnsureAsync(context, modules, Tenant, "siigo.settings.manage", CancellationToken.None);
    }

    [Fact]
    public async Task NeitherModuleIsTheModuleNotEnabled403()
    {
        var context = new Context(Tenant, "siigo.settings.manage", "invoicing.settings.manage");
        var modules = new Modules(
            TenantModuleSet.FromStored(TenantModuleKeys.All.Where(key => key.Value is not ("siigo" or "invoicing"))));

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            SiigoAuthorization.EnsureAsync(context, modules, Tenant, "siigo.settings.manage", CancellationToken.None));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
    }

    [Theory]
    [InlineData("siigo.settings.manage")]
    [InlineData("siigo.invoice.issue")]
    [InlineData("siigo.calls.read")]
    public async Task NeitherPermissionIs403(string siigoPermission)
    {
        // Tiene los otros dos de cada familia, pero no el que pide la ruta ni su equivalente.
        var others = AllPermissions
            .Where(permission => !permission.EndsWith(siigoPermission["siigo.".Length..], StringComparison.Ordinal))
            .ToArray();
        var context = new Context(Tenant, others);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            SiigoAuthorization.EnsureAsync(context, AllModules(), Tenant, siigoPermission, CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
    }

    [Fact]
    public async Task APermissionOfAnotherTenantIsDeniedEvenWithTheNewOne()
    {
        var context = new Context(Guid.CreateVersion7(), "invoicing.settings.manage");

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            SiigoAuthorization.EnsureAsync(context, AllModules(), Tenant, "siigo.settings.manage", CancellationToken.None));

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
