using Npgsql;

namespace Qep.Testing;

/// <summary>
/// Siembra la empresa que <c>CompanyReferenceLock</c> exige para guardar una cuenta de cobro (Store, Shopify): sin la fila
/// en el tenant, guardar la tienda falla. Se compila dentro de cada proyecto <c>*.IntegrationTests</c> desde
/// <c>tests/Directory.Build.props</c>.
/// </summary>
internal static class CompanySeed
{
    /// <summary>
    /// La fila mínima de <c>companies.companies</c>: activa, CO/NIT, con <c>tax_id</c> derivado del id (dos empresas del mismo
    /// tenant no chocan) y la primera ciudad de <c>geography.cities</c>. Idempotente (<c>ON CONFLICT (id) DO NOTHING</c>).
    /// </summary>
    public static async Task InsertAsync(string connectionString, Guid tenantId, Guid companyId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO companies.companies (id, tenant_id, name, tax_id, country, document_type, city_id, is_active, version, created_at, updated_at)
            VALUES (@id, @tenantId, 'Empresa de pruebas', @taxId, 'CO', 'NIT', (SELECT id FROM geography.cities LIMIT 1), true, 1, now(), now())
            ON CONFLICT (id) DO NOTHING
            """,
            connection);
        command.Parameters.AddWithValue("id", companyId);
        command.Parameters.AddWithValue("tenantId", tenantId);
        command.Parameters.AddWithValue("taxId", companyId.ToString("N")[..9]);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
