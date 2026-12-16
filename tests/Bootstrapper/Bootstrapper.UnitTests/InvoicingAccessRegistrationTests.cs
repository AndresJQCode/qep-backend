using Bootstrapper.Registration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 520 (CA-2): qué alias de acceso registra la composición. Sólo el que alguien consulta: el de <c>invoicing.invoice.issue</c>, que
/// piden las facturas y las tandas (<c>InvoiceSupport.AuthorizeAsync</c>) y el worker de tandas (<c>InvoicingBatchItemInvoker</c>). Uno de
/// configuración o de llamadas sin consumidor abriría esas operaciones con el permiso de Siigo el día que alguien use la sobrecarga con
/// alias.
/// </summary>
public sealed class InvoicingAccessRegistrationTests
{
    [Fact]
    public void OnlyTheIssuePermissionAcceptsTheOldOne()
    {
        var services = new ServiceCollection();
        services.AddInvoicingModule();
        services.AddInvoicingModuleAdapters();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var access = scope.ServiceProvider.GetRequiredService<InvoicingAccess>();

        Assert.Equal(["invoicing.invoice.issue", "siigo.invoice.issue"], access.Accepted(InvoicingPermissions.InvoiceIssue));
        Assert.Equal(["invoicing.settings.manage"], access.Accepted(InvoicingPermissions.SettingsManage));
        Assert.Equal(["invoicing.calls.read"], access.Accepted(InvoicingPermissions.CallsRead));
        Assert.Equal([ModuleKeys.Invoicing, ModuleKeys.Siigo], access.AcceptedModules);
    }
}
