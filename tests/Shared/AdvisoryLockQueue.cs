using System.Diagnostics;
using Npgsql;

namespace Qep.Testing;

/// <summary>Las carreras contra un candado de referencias: esperar a que las peticiones estén en cola detrás de él, así el orden no
/// depende de cuánto tarde cada una.</summary>
internal static class AdvisoryLockQueue
{
    /// <summary>Espera a que <paramref name="count"/> transacciones esperen el candado de <paramref name="key"/>. Si
    /// <paramref name="request"/> termina antes de encolarse, la prueba falla; si es una petición HTTP, con su respuesta.</summary>
    public static async Task WaitAsync(string connectionString, string key, long count, Task request)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
             WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1
               AND ((classid::bigint << 32) | objid::bigint) = hashtextextended(@key, 0)
            """,
            connection);
        command.Parameters.AddWithValue("key", key);
        var clock = Stopwatch.StartNew();
        while ((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))! < count)
        {
            if (request.IsCompleted)
            {
                if (request is Task<HttpResponseMessage> http)
                {
                    var early = await http;
                    Assert.Fail($"The request answered before queueing: {(int)early.StatusCode} " +
                        await early.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
                }

                await request;
                Assert.Fail("The request finished before queueing.");
            }

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The request never queued on the lock.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
