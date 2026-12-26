using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>La doble capa de las facturas y las tandas: tenant de la ruta y permiso <c>invoicing.invoice.issue</c>, y módulo
/// <c>invoicing</c>. El permiso anterior de Siigo ya no vale.</summary>
public sealed class InvoicingAuthorizationTests
{
    private readonly Guid _tenant = Guid.CreateVersion7();

    // Todos los módulos menos el que se quiere apagar: así las dependencias se cumplen y sólo falta el que se prueba.
    private static FakeModules AllBut(params TenantModuleKey[] off) =>
        new(TenantModuleSet.FromStored(TenantModuleKeys.All.Where(key => !off.Contains(key)).ToArray()));

    private Task EnsureAsync(FakeExecutionContext context, FakeModules modules) =>
        InvoicingAuthorization.EnsureAsync(context, modules, _tenant, InvoicingPermissions.InvoiceIssue, CancellationToken.None);

    [Fact]
    public async Task TheInvoicingPermissionAndModulePass() =>
        await EnsureAsync(new FakeExecutionContext(_tenant, "invoicing.invoice.issue"), AllBut());

    [Fact]
    public async Task TheOldSiigoPermissionIsDenied()
    {
        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => EnsureAsync(new FakeExecutionContext(_tenant, "siigo.invoice.issue"), AllBut()));

        Assert.Equal("authorization.denied", denied.Code);
    }

    [Fact]
    public async Task WithTheModuleOffItIsNotEnabled()
    {
        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => EnsureAsync(new FakeExecutionContext(_tenant, "invoicing.invoice.issue"), AllBut(TenantModuleKeys.Invoicing)));

        Assert.Equal("tenancy.module_not_enabled", denied.Code);
    }

    [Fact]
    public async Task AnotherTenantIsDenied()
    {
        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => EnsureAsync(new FakeExecutionContext(Guid.CreateVersion7(), "invoicing.invoice.issue"), AllBut()));

        Assert.Equal("authorization.denied", denied.Code);
    }
}
