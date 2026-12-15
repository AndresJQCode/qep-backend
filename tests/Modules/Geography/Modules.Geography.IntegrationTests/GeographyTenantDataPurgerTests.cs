using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Geography.Application;
using Modules.Geography.Domain;
using Modules.Geography.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Geography.IntegrationTests.GeographyApiHarness;

namespace Modules.Geography.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y R4 (mensajería, tarea 5): el purgador de Geography borra sólo las ocurrencias de la empresa que se elimina.
/// La bandeja de ciudades sin resolver es global (sin <c>tenant_id</c>) y se queda, con la ocurrencia de la otra empresa. Se siembra
/// por los dos reporteros, la entrada del módulo que usan Shopify y Siigo.
/// </summary>
public sealed class GeographyTenantDataPurgerTests
{
    private static readonly DateTimeOffset Seen = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoOccurrenceOfTheTenantAndKeepsTheGlobalInbox()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        using var warmUpClient = factory.CreateClient();
        var department = await ValleAsync(factory);
        var tenant = Guid.CreateVersion7();
        var witness = Guid.CreateVersion7();
        // Las dos empresas reportan el mismo texto: una sola fila global por bandeja, con una ocurrencia de cada una.
        foreach (var reporter in new[] { tenant, witness })
        {
            Assert.Equal(UnresolvedCityReportOutcome.Recorded, (await ReportAsync(factory, Colombian(reporter, department))).Outcome);
            Assert.Equal(ForeignCityReportOutcome.Recorded, await ReportAsync(factory, new ForeignCityReport(reporter, Guid.CreateVersion7(), "US", "Miamy", Seen)));
        }

        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "geography");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.Equal(2, purged);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness));
        var geography = scope.ServiceProvider.GetRequiredService<GeographyDbContext>();
        Assert.Single(await geography.UnresolvedCities.AsNoTracking().ToListAsync(Ct));
        Assert.Single(await geography.UnresolvedForeignCities.AsNoTracking().ToListAsync(Ct));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    private static UnresolvedCityReport Colombian(Guid tenantId, DepartmentId department) =>
        new(
            tenantId,
            "shopify",
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            null,
            department,
            "Calli",
            "Calle 5 # 10-20, Barrio San Fernando",
            null,
            false,
            false,
            Seen);

    // Un scope por reporte, como cada entrega del webhook o cada vista previa de Siigo.
    private static async Task<UnresolvedCityReportResult> ReportAsync(QepApiFactory factory, UnresolvedCityReport report)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IUnresolvedCityReporter>().ReportAsync(report, Ct);
    }

    private static async Task<ForeignCityReportOutcome> ReportAsync(QepApiFactory factory, ForeignCityReport report)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IForeignCityReporter>().ReportAsync(report, Ct);
    }

    private static async Task<DepartmentId> ValleAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<GeographyDbContext>();
        return (await dbContext.Departments.SingleAsync(value => value.DivipolaCode == "76", Ct)).Id;
    }
}
