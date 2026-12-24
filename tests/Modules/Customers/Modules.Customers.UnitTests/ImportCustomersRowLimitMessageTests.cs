using Modules.Customers.Application;
using Modules.Customers.Domain;
using static Modules.Customers.UnitTests.CustomerWriteDoubles;

namespace Modules.Customers.UnitTests;

/// <summary>El importador marca <c>ExceedsRowLimit</c> por dos causas: más filas con datos que el tope, o una hoja que llega hasta una
/// fila más allá del tope (una celda suelta al final). El mensaje del 422 tiene que ser veraz en las dos, sin cambiar el código.</summary>
public sealed class ImportCustomersRowLimitMessageTests
{
    private sealed class OverLimitImporter : IExcelCustomerImporter
    {
        public ExcelCustomerImportFile Parse(Stream content, int maxRows, CancellationToken cancellationToken) =>
            new(true, [], ExceedsRowLimit: true);
    }

    [Fact]
    public async Task TheTooManyRowsMessageNamesTheLimitAndTheLeftoverRowsCase()
    {
        var handler = new ImportCustomersHandler(
            new FakeCustomerRepository(), null!, null!, null!, null!, null!, null!, new OverLimitImporter(),
            null!, null!, new EngagementTestBed.Context(Tenant, EngagementTestBed.UserA, CustomersPermissions.CustomerImport),
            new FixedClock(), new TenantDirectory(), new PlusNormalizer(), new CustomerImportLimits(3));

        var error = await Assert.ThrowsAsync<CustomersDomainException>(() => handler.HandleAsync(
            new ImportCustomersCommand(Tenant, "clientes.xlsx", 10, new MemoryStream([1])), CancellationToken.None));

        Assert.Equal("customers.import.too_many_rows", error.Code);
        Assert.Contains("3", error.Message, StringComparison.Ordinal);
        Assert.Contains("delete the leftover rows", error.Message, StringComparison.Ordinal);
    }
}
