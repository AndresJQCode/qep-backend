using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// Spec 2026-12-15 (facturas y tandas), «El acceso de hoy no se pierde»: un usuario con sólo el permiso alias y un tenant con sólo el módulo
/// alias pasan; sin ninguno, 403.
/// </summary>
public sealed class InvoicingAccessTests
{
    private readonly Guid _tenant = Guid.CreateVersion7();

    private static InvoicingAccess Access() => new(
        [new InvoicingAccessAlias(InvoicingPermissions.InvoiceIssue, "siigo.invoice.issue")],
        [new InvoicingModuleAlias(TenantModuleKeys.Siigo)]);

    // Todos los módulos menos los que se quieren apagar: así las dependencias de cada uno se cumplen y sólo falta el que se prueba.
    private static FakeModules AllBut(params TenantModuleKey[] off) =>
        new(TenantModuleSet.FromStored(TenantModuleKeys.All.Where(key => !off.Contains(key)).ToArray()));

    private Task EnsureAsync(FakeExecutionContext context, FakeModules modules) =>
        InvoicingAuthorization.EnsureAsync(context, modules, Access(), _tenant, InvoicingPermissions.InvoiceIssue, CancellationToken.None);

    [Fact]
    public async Task AnAliasPermissionAndAnAliasModuleAreEnough() =>
        await EnsureAsync(new FakeExecutionContext(_tenant, "siigo.invoice.issue"), AllBut(TenantModuleKeys.Invoicing));

    [Fact]
    public async Task TheOwnPermissionAndModuleKeepWorking() =>
        await EnsureAsync(new FakeExecutionContext(_tenant, InvoicingPermissions.InvoiceIssue), AllBut(TenantModuleKeys.Siigo));

    [Fact]
    public async Task WithoutThePermissionNorItsAliasItIsDenied()
    {
        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => EnsureAsync(new FakeExecutionContext(_tenant, "siigo.calls.read"), AllBut()));

        Assert.Equal("authorization.denied", denied.Code);
    }

    [Fact]
    public async Task WithNeitherModuleItIsTheModuleNotEnabled()
    {
        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => EnsureAsync(new FakeExecutionContext(_tenant, "siigo.invoice.issue"), AllBut(TenantModuleKeys.Invoicing, TenantModuleKeys.Siigo)));

        Assert.Equal("tenancy.module_not_enabled", denied.Code);
    }
}
