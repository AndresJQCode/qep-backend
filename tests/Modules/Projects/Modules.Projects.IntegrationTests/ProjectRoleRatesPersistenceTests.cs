using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda de las tarifas de un rol (spec 2026-12-22, tarjeta 713): la base en <c>hourly_rate</c> con su moneda y las demás en
/// <c>other_rates</c> (jsonb). Lo guardado es lo que se prueba: el texto de las columnas y la ida y vuelta por el repositorio, cada escritura en su propio scope.</summary>
public sealed class ProjectRoleRatesPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid RoleId = Guid.Parse("01900000-0000-7000-8000-000000000a71");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static async Task<string> ScalarAsync(QepApiFactory factory, string sql)
    {
        await using var connection = new NpgsqlConnection(factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task SaveNewRoleAsync(QepApiFactory factory, RoleRates rates)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectRoleRepository>()
            .Add(ProjectRole.Create(Tenant, RoleId, "Desarrollo", rates, "COP", false, 1, Now));
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<ProjectRole> ReadRoleAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var roles = await scope.ServiceProvider.GetRequiredService<IProjectRoleRepository>().ListAsync(Tenant, TestContext.Current.CancellationToken);
        return Assert.Single(roles);
    }

    [Fact]
    public async Task TheBaseAndTheOtherCurrenciesRoundTripAndTheBaseIsNeverRepeated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        await SaveNewRoleAsync(factory, RoleRates.Of(("USD", 35m), ("COP", 120_000m)));

        Assert.Equal(
            "COP|120000.00|{\"USD\": 35}",
            await ScalarAsync(factory, $"SELECT currency || '|' || hourly_rate::text || '|' || other_rates::text FROM projects.roles WHERE id = '{RoleId}'"));
        var role = await ReadRoleAsync(factory);
        Assert.Equal("COP", role.Currency);
        Assert.Equal(120_000m, role.HourlyRate);
        Assert.Equal(new Dictionary<string, decimal> { ["USD"] = 35m }, role.OtherRates);
        Assert.Equal(35m, role.RateIn("USD", "COP"));
        Assert.Equal(120_000m, role.RateIn("COP", "COP"));
        Assert.Null(role.RateIn("EUR", "COP"));
    }

    [Fact]
    public async Task ChangingTheRatesRewritesTheMapAndAMapEmptiedByTheChangeStaysAnObject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SaveNewRoleAsync(factory, RoleRates.Of(("COP", 120_000m), ("USD", 35m)));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var role = Assert.Single(await scope.ServiceProvider.GetRequiredService<IProjectRoleRepository>()
                .ListAsync(Tenant, TestContext.Current.CancellationToken));
            role.Place("Desarrollo", RoleRates.Of(("COP", 121_000m), ("USD", 36m), ("EUR", 30.5m)), "COP", false, 1, Now.AddHours(1));
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            "121000.00|{\"EUR\": 30.5, \"USD\": 36}",
            await ScalarAsync(factory, $"SELECT hourly_rate::text || '|' || other_rates::text FROM projects.roles WHERE id = '{RoleId}'"));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var role = Assert.Single(await scope.ServiceProvider.GetRequiredService<IProjectRoleRepository>()
                .ListAsync(Tenant, TestContext.Current.CancellationToken));
            role.Place("Desarrollo", RoleRates.Of(("COP", 121_000m)), "COP", false, 1, Now.AddHours(2));
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal("{}", await ScalarAsync(factory, $"SELECT other_rates::text FROM projects.roles WHERE id = '{RoleId}'"));
    }

    // Lo que escribe un pod viejo durante el despliegue: sólo hourly_rate, sin moneda ni mapa. La columna toma su valor por defecto.
    [Fact]
    public async Task ARoleWrittenWithoutTheNewColumnsHasNoCurrencyAndAnEmptyMapAndIsReadInTheTenantCurrency()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
             INSERT INTO projects.roles (id, tenant_id, name, hourly_rate, is_archived, position, created_at, updated_at)
             VALUES ('{RoleId}', '{TenantId}', 'Desarrollo', 120000, false, 1, now(), now())
             """);

        var role = await ReadRoleAsync(factory);

        Assert.Null(role.Currency);
        Assert.Empty(role.OtherRates);
        Assert.Equal(120_000m, role.RateIn("COP", "COP"));
        Assert.Null(role.RateIn("USD", "COP"));
        // Guardarlo de nuevo con la tarifa de siempre le escribe la moneda.
        await using var scope = factory.Services.CreateAsyncScope();
        var tracked = Assert.Single(await scope.ServiceProvider.GetRequiredService<IProjectRoleRepository>().ListAsync(Tenant, TestContext.Current.CancellationToken));
        tracked.Place("Desarrollo", tracked.RatesOf("COP"), "COP", false, 1, Now);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal("COP", await ScalarAsync(factory, $"SELECT currency FROM projects.roles WHERE id = '{RoleId}'"));
    }

    [Fact]
    public async Task TheDatabaseRejectsACurrencyThatIsNotThreeCapitalLetters()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SaveNewRoleAsync(factory, RoleRates.Of(("COP", 120_000m)));

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => ProjectsQuotationSeed.ExecuteSqlAsync(
            factory, $"UPDATE projects.roles SET currency = 'usd' WHERE id = '{RoleId}'"));

        Assert.Contains("CK_roles_currency", failure.ToString(), StringComparison.Ordinal);
    }
}
