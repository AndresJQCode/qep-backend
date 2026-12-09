using BuildingBlocks.Application;
using Npgsql;

namespace Qep.Testing;

/// <summary>
/// Las filas que una empresa tiene en cada columna que declara un <see cref="ITenantDataPurger"/> (spec 2026-12-09): la base
/// de las pruebas de cada purgador, que afirman ceros después de purgar y lo mismo antes y después para la empresa testigo. Los
/// nombres salen de la lista del propio purgador, nunca de una entrada. Se compila dentro de cada proyecto
/// <c>*.IntegrationTests</c> desde <c>tests/Directory.Build.props</c>.
/// </summary>
internal static class TenantDataPurgerRows
{
    /// <param name="keyWithColumn">Con <c>false</c> la clave es la tabla; con <c>true</c>, <c>tabla.columna</c>, para los purgadores
    /// que declaran dos columnas de la misma tabla (<c>orders.tenant_id</c> y <c>orders.buyer_tenant_id</c>).</param>
    public static async Task<Dictionary<string, long>> OfAsync(
        string connectionString, ITenantDataPurger purger, Guid tenantId, bool keyWithColumn = false)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var rows = new Dictionary<string, long>();
        foreach (var table in purger.Tables)
        {
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {table.Schema}.{table.Table} WHERE {table.Column} = @tenant", connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            rows[keyWithColumn ? $"{table.Table}.{table.Column}" : table.Table] =
                (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        }

        return rows;
    }
}
