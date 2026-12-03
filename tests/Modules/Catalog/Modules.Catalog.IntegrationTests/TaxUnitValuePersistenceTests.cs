using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

/// <summary>El valor de la UVT por país y año: el mapeo y la clave (country, year).</summary>
public sealed class TaxUnitValuePersistenceTests
{
    private static readonly Guid Operator = Guid.Parse("01900000-0000-7000-8000-00000000d001");
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ValuesRoundTripAndReplaceKeepsOneRowPerYear()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var token = TestContext.Current.CancellationToken;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ITaxUnitValueRepository>()
                .Add(TaxUnitValue.Create("CO", 2026, 49799m, Operator, Now, 2026));
            await scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>().SaveChangesAsync(token);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ITaxUnitValueRepository>();
            var found = await repository.FindAsync("CO", 2026, token);
            Assert.NotNull(found);
            found.Replace(52374.5m, Operator, Now.AddDays(1));
            await scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>().SaveChangesAsync(token);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ITaxUnitValueRepository>();
            var list = await repository.ListAsync("CO", token);

            var row = Assert.Single(list);
            Assert.Equal(2026, row.Year);
            Assert.Equal(52374.5m, row.Value);
            Assert.Equal(Operator, row.UpdatedBy);
            Assert.True(await repository.AnyAsync("CO", token));
            Assert.False(await repository.AnyAsync("ES", token));
        }
    }
}
