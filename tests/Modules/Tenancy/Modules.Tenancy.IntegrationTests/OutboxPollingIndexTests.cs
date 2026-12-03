using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

// Cada consumidor del outbox (Audit, Notifications, Pipeline, Shopify, Storage, Identity) consulta cada 10–15 s
// `WHERE event_name = … ORDER BY occurred_at` con un anti-join contra su inbox. Sin índice por event_name, cada tick
// era un seq scan de la tabla entera (en producción, 672 M tuplas leídas con 7.8 k filas, 2026-10-29).
public sealed class OutboxPollingIndexTests
{
    private const string IndexName = "IX_outbox_messages_event_name_occurred_at";

    [Fact]
    public async Task TheConsumerPollingQueryUsesTheEventNameIndex()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.ConnectionString;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        // Con pocas filas el planificador prefiere el barrido; apagarlo deja ver qué índice sirve la consulta.
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off", connection))
        {
            await off.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var explain = new NpgsqlCommand(
            """
            EXPLAIN SELECT * FROM platform.outbox_messages
            WHERE event_name = 'platform.audit.recorded.v1'
            ORDER BY occurred_at
            LIMIT 20
            """,
            connection);
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                plan.Add(reader.GetString(0));
            }
        }

        Assert.Contains(plan, line => line.Contains(IndexName, StringComparison.Ordinal));
    }
}
