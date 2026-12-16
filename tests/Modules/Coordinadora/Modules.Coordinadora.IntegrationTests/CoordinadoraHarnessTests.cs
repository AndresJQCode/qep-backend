using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Invoicing.Infrastructure.Batches;
using static Modules.Coordinadora.IntegrationTests.CoordinadoraApiHarness;

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>Tarjeta 520 (CA-6): el host de las pruebas de Coordinadora no corre solo el worker de tandas de facturación, así que no compite
/// con lo que la prueba arma. Se mira lo que el host lee, no el archivo del harness.</summary>
public sealed class CoordinadoraHarnessTests
{
    [Fact]
    public async Task TheHostDoesNotRunTheInvoiceBatchWorker()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var options = factory.Services.GetRequiredService<IOptions<InvoiceBatchOptions>>().Value;

        Assert.Equal(3600, options.PollSeconds);
    }
}
