using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Modules.Coordinadora.IntegrationTests.CoordinadoraApiHarness;

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Coordinadora deja sin filas la configuración y las guías de la empresa que se elimina (el
/// rótulo va en la fila de la guía) y no toca las de la otra. Se siembra por la API con el doble de Coordinadora y el recaudo apagado.
/// </summary>
public sealed class CoordinadoraTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoCoordinadoraRowOfTheTenant()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, Ct));
        var witnessId = await world.AddAnotherTenantWithAGuideAsync();
        using var scope = world.Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "coordinadora");
        var witnessBefore = await RowsAsync(world.ConnectionString, purger, witnessId);
        var before = await RowsAsync(world.ConnectionString, purger, world.TenantId);
        // La guía lleva el rótulo con los datos del destinatario: sin la fila, no queda nada de eso.
        Assert.All(purger.Tables, table => Assert.True(before[table.Table] > 0, $"{table.Table} was not seeded"));
        Assert.True(witnessBefore["shipments"] > 0);

        var purged = await purger.PurgeAsync(world.TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(world.ConnectionString, purger, world.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(world.ConnectionString, purger, witnessId));
        Assert.Equal(0, await purger.PurgeAsync(world.TenantId, Ct));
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
            rows[table.Table] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return rows;
    }
}
