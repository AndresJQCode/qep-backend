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
                $"""SELECT count(*) FROM "{table.Schema}"."{table.Table}" WHERE "{table.Column}" = @tenant""", connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            rows[keyWithColumn ? $"{table.Table}.{table.Column}" : table.Table] =
                (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        }

        return rows;
    }

    /// <summary>
    /// La huella de las filas de una empresa en cada columna que declara alguno de <paramref name="purgers"/> (spec 2026-12-09
    /// §2.5, la guarda de eliminación): el conteo y un hash del contenido de las filas, así un <c>UPDATE</c> también se ve. Con todos
    /// los purgadores del host, «igual antes y después» es «no escribió ninguna fila de la empresa en ningún módulo». Los nombres van
    /// entre comillas: <c>authorization</c> es palabra reservada de Postgres.
    /// </summary>
    public static async Task<Dictionary<string, string>> FingerprintAsync(
        string connectionString, IEnumerable<ITenantDataPurger> purgers, Guid tenantId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var fingerprint = new Dictionary<string, string>();
        foreach (var table in purgers.SelectMany(purger => purger.Tables).Distinct())
        {
            await using var command = new NpgsqlCommand(
                $"""
                SELECT count(*)::text || ':' || coalesce(md5(string_agg(row_data::text, '|' ORDER BY row_data::text)), '')
                FROM "{table.Schema}"."{table.Table}" row_data WHERE row_data."{table.Column}" = @tenant
                """,
                connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            fingerprint[$"{table.Schema}.{table.Table}.{table.Column}"] = (string)(await command.ExecuteScalarAsync(cancellationToken))!;
        }

        return fingerprint;
    }

    /// <summary>Las columnas de <see cref="FingerprintAsync"/> cuya huella cambió: <c>Assert.Empty</c> sobre esto nombra la tabla
    /// escrita, donde comparar los diccionarios enteros sólo diría que difieren.</summary>
    public static IReadOnlyList<string> Changed(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) =>
        [.. before.Keys.Union(after.Keys).Where(key => before.GetValueOrDefault(key) != after.GetValueOrDefault(key)).Order(StringComparer.Ordinal)];
}
