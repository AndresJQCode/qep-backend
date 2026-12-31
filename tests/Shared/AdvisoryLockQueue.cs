using System.Diagnostics;
using Npgsql;

namespace Qep.Testing;

/// <summary>Las carreras contra un candado asesor: esperar a que las peticiones estén en cola detrás de él, así el orden no depende
/// de cuánto tarde cada una.</summary>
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
        await PollAsync(command, count, TimeSpan.FromSeconds(30), async () =>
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
        });
    }

    /// <summary>Espera a que <paramref name="count"/> transacciones (una, si no se dice) esperen un candado asesor que
    /// <paramref name="holder"/> tiene tomado.
    /// Se cruza por la clave del candado, así que uno ajeno no cuenta y no importa con qué función de hash se calculó.
    /// A diferencia de <see cref="WaitAsync"/>: si <paramref name="request"/> falla, se relanza su error, pero si termina bien sin
    /// encolarse se sigue esperando, porque otro puede estar haciendo su trabajo (un tick del timer que le ganó el reclamo); y el
    /// límite lo da quien llama.</summary>
    public static async Task WaitBehindAsync(NpgsqlConnection holder, Task request, TimeSpan timeout, long count = 1)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks waiting
              JOIN pg_locks held USING (locktype, database, classid, objid, objsubid)
             WHERE held.locktype = 'advisory' AND held.pid = pg_backend_pid() AND held.granted AND NOT waiting.granted
            """,
            holder);
        await PollAsync(command, count, timeout, async () =>
        {
            if (request.IsFaulted)
            {
                await request;
            }
        });
    }

    private static async Task PollAsync(NpgsqlCommand waiting, long count, TimeSpan timeout, Func<Task> checkRequest)
    {
        var clock = Stopwatch.StartNew();
        long queued;
        while ((queued = (long)(await waiting.ExecuteScalarAsync(TestContext.Current.CancellationToken))!) < count)
        {
            await checkRequest();
            Assert.True(clock.Elapsed < timeout, $"Only {queued} of {count} expected transactions queued on the lock.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
