using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Modules.Wholesale.IntegrationTests.WholesaleApiHarness;

namespace Modules.Wholesale.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Mayorista deja sin filas los distribuidores (con sus invitaciones) y las listas de precios del
/// mayorista que se elimina, y no toca los de otro. Se siembra por la API de invitaciones y se mira la base.
/// </summary>
public sealed class WholesaleTenantDataPurgerTests(SharedWholesaleHost host) : IClassFixture<SharedWholesaleHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task ThePurgeLeavesNoWholesaleRowOfTheTenant()
    {
        var (wholesaler, _, _) = await InvitedAsync(Factory, email: "uno@distri.co", identificationNumber: "900111111");
        var (witness, _, _) = await InvitedAsync(Factory, email: "dos@distri.co", identificationNumber: "900222222");
        var connectionString = Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        using var scope = Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "wholesale");
        var witnessBefore = await RowsAsync(connectionString, purger, witness.TenantId);
        var before = await RowsAsync(connectionString, purger, wholesaler.TenantId);
        Assert.True(before["distributors.tenant_id"] > 0);
        Assert.Equal(
            1L,
            await CountAsync(
                connectionString,
                $"SELECT count(*) FROM wholesale.distributor_invitations i JOIN wholesale.distributors d ON d.id = i.distributor_id WHERE d.tenant_id = '{wholesaler.TenantId}'"));

        var purged = await purger.PurgeAsync(wholesaler.TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(connectionString, purger, wholesaler.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(connectionString, purger, witness.TenantId));
        // La invitación cayó con su distribuidor (cascada) y la del testigo sigue.
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM wholesale.distributor_invitations"));
        Assert.Equal(0, await purger.PurgeAsync(wholesaler.TenantId, Ct));
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<Dictionary<string, long>> RowsAsync(string connectionString, ITenantDataPurger purger, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var rows = new Dictionary<string, long>();
        foreach (var table in purger.Tables)
        {
            // El nombre sale de la lista del propio purgador, nunca de una entrada.
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {table.Schema}.{table.Table} WHERE {table.Column} = @tenant", connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            rows[$"{table.Table}.{table.Column}"] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return rows;
    }
}
