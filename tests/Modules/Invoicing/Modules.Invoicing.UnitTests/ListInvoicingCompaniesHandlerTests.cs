using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

// GET /invoicing/companies: la fila de una empresa nombra a su proveedor, registrado o no.
public sealed class ListInvoicingCompaniesHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ACompanyOfAnUnregisteredProviderShowsItsKey()
    {
        var tenant = Guid.CreateVersion7();
        var retiredCompany = Guid.CreateVersion7();
        var registeredCompany = Guid.CreateVersion7();
        var connection = Guid.CreateVersion7();
        var companies = new FakeCompanyDirectory()
            .With(retiredCompany, "Andina", "900000001")
            .With(registeredCompany, "Bolivar", "900000002");
        var repository = new FakeAssignmentRepository();
        var retiredRow = CompanyInvoicingProvider.Create(tenant, retiredCompany, Now);
        retiredRow.Assign("retirado", Guid.CreateVersion7(), Now);
        repository.Rows.Add(retiredRow);
        var registeredRow = CompanyInvoicingProvider.Create(tenant, registeredCompany, Now);
        registeredRow.Assign("siigo", connection, Now);
        repository.Rows.Add(registeredRow);
        var provider = new FakeProvider("siigo", "Siigo", new EventLog()).WithConnection(connection, "Siigo principal");
        var handler = new ListInvoicingCompaniesHandler(
            new FakeExecutionContext(tenant, InvoicingPermissions.SettingsManage),
            FakeModules.AllEnabled(),
            companies,
            repository,
            [provider]);

        var result = await handler.HandleAsync(new ListInvoicingCompaniesQuery(tenant), CancellationToken.None);

        Assert.Equal(
            [new InvoicingProviderRefDto("retirado", "retirado"), new InvoicingProviderRefDto("siigo", "Siigo")],
            result.Companies.Select(company => company.Provider));
    }
}
