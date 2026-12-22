using Npgsql;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Siembra por SQL la lista «Mayoristas» para las pruebas de la lista base (spec 2026-12-18) que no pueden usar la API: la que la
/// escribe dentro de una transacción ajena con el candado tomado, y la de la migración, sin host.
/// </summary>
internal static class PriceListRows
{
    public static async Task InsertWholesalersAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        decimal adjustmentPercent,
        long version,
        DateTimeOffset writtenAt,
        NpgsqlTransaction? transaction = null)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO catalog.price_lists
                (id, tenant_id, name, adjustment_percent, visibility, category_ids, excluded_category_ids,
                 excluded_product_ids, show_prices, version, created_at, updated_at)
            VALUES (gen_random_uuid(), @tenant, 'Mayoristas', @adjustment, 'AllActive', '{}'::uuid[], '{}'::uuid[], '{}'::uuid[],
                    true, @version, @at, @at)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("adjustment", adjustmentPercent);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("at", writtenAt);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
