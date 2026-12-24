using Bootstrapper.Registration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 520 (CA-2): qué alias de acceso registra la composición. Sólo los que alguien consulta: el de <c>invoicing.invoice.issue</c>,
/// que piden las facturas y las tandas (<c>InvoiceSupport.AuthorizeAsync</c>) y el worker de tandas (<c>InvoicingBatchItemInvoker</c>), y
/// el de <c>invoicing.calls.read</c>, que consulta la lectura de las llamadas fallidas cuando la ruta vieja llega por el gateway. Uno de
/// configuración sin consumidor abriría esa operación con el permiso de Siigo el día que alguien use la sobrecarga con alias.
/// </summary>
public sealed class InvoicingAccessRegistrationTests
{
    [Fact]
    public void TheIssueAndCallsPermissionsAcceptTheOldOnes()
    {
        var services = new ServiceCollection();
        services.AddInvoicingModule();
        services.AddInvoicingModuleAdapters();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var access = scope.ServiceProvider.GetRequiredService<InvoicingAccess>();

        Assert.Equal(["invoicing.invoice.issue", "siigo.invoice.issue"], access.Accepted(InvoicingPermissions.InvoiceIssue));
        Assert.Equal(["invoicing.settings.manage"], access.Accepted(InvoicingPermissions.SettingsManage));
        Assert.Equal(["invoicing.calls.read", "siigo.calls.read"], access.Accepted(InvoicingPermissions.CallsRead));
        Assert.Equal([ModuleKeys.Invoicing, ModuleKeys.Siigo], access.AcceptedModules);
    }
}
