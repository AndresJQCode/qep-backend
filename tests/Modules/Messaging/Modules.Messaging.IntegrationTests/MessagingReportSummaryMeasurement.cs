using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;
using static Modules.Messaging.IntegrationTests.MessagingReportApiTests;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-03 D-7: el arnés que mide <c>/reports/summary</c> con datos sintéticos, para repetir la medida en otra máquina (el Mac del
/// owner) sin reescribirlo. <b>No corre en la suite</b>: siembra millones de filas y tarda minutos. Se enciende con
/// <c>QEP_REPORT_MEASURE=1</c> y se corre filtrado por nombre:
/// <code>
/// $env:QEP_REPORT_MEASURE = "1"
/// dotnet test tests/Modules/Messaging/Modules.Messaging.IntegrationTests --filter "FullyQualifiedName~MessagingReportSummaryMeasurement" --logger "console;verbosity=detailed"
/// </code>
/// Variables:
/// <list type="bullet">
/// <item><c>QEP_REPORT_MEASURE_SCALE</c>: 1 = 40 000 conversaciones en A y 15 000 en B.</item>
/// <item><c>QEP_REPORT_MEASURE_CASES</c>: qué casos correr, por su nombre exacto y separados por <c>;</c> (<c>A, 92 días</c>,
/// <c>B, 92 días</c>, <c>A, 24 meses</c>, <c>A, 1 día de hace 18 meses</c>). Vacía, todos.</item>
/// <item><c>QEP_REPORT_MEASURE_EXPLAIN=1</c>: imprime antes de cada caso el <c>EXPLAIN (ANALYZE, BUFFERS)</c> de <c>SessionsSql</c>.</item>
/// <item><c>QEP_REPORT_MEASURE_REFERENCE=0</c>: no corre la consulta de referencia, la de cinco <c>LATERAL</c> por sesión, que a 24 meses
/// tarda minutos.</item>
/// <item><c>QEP_REPORT_MEASURE_OUT</c>: archivo donde copiar el resultado.</item>
/// </list>
/// Siempre mide con <c>IX_messages_conversation_created</c>, que crea la migración: ya no compara «sin índice» (esas cifras están en el spec).
/// <para>
/// Son datos sintéticos de esta generación (no la del spec, que no se commiteó): sirven para comparar dentro de la misma corrida, no contra
/// producción. La comparación fila a fila entre <see cref="IMessagingReportSource.LoadAsync"/> y la referencia es lo que amarra que una
/// reescritura no mueva los números.
/// </para>
/// </summary>
public sealed class MessagingReportSummaryMeasurement
{
    private const string Off = "Arnés de medición (spec 2026-12-03 D-7): se enciende con QEP_REPORT_MEASURE=1.";

    public static bool Enabled => Environment.GetEnvironmentVariable("QEP_REPORT_MEASURE") == "1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    private static readonly DateTimeOffset Now = new(2026, 10, 29, 5, 0, 0, TimeSpan.Zero);

    private static double Scale =>
        double.TryParse(Environment.GetEnvironmentVariable("QEP_REPORT_MEASURE_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)
            ? scale
            : 1.0;

    [Fact(Skip = Off, SkipUnless = nameof(Enabled))]
    public async Task MeasureTheSummarySessionsQuery()
    {
        var log = new StringBuilder();
        void Say(string line)
        {
            log.AppendLine(line);
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }

        await using var database = await StartDatabaseAsync();
        using var a = await ArrangeAsync(database);
        using var b = await ArrangeAsync(database, line: 2);
        var connectionString = database.GetConnectionString();

        // Cargar con el GIN de búsqueda cuesta más que todo lo demás, y el reporte no lo usa.
        await ExecuteAsync(connectionString, "DROP INDEX IF EXISTS messaging.\"IX_messages_tenant_search\"");
        var seeding = Stopwatch.StartNew();
        await SeedAsync(a, (int)(40_000 * Scale), 0.42);
        await SeedAsync(b, (int)(15_000 * Scale), 0.17);
        await ExecuteAsync(connectionString, "ANALYZE messaging.messages; ANALYZE messaging.conversations");
        Say($"Siembra: {seeding.Elapsed.TotalSeconds:F1} s, escala {Scale.ToString(CultureInfo.InvariantCulture)}");
        Say(await DescribeAsync(connectionString, a.Tenant.TenantId, "A"));
        Say(await DescribeAsync(connectionString, b.Tenant.TenantId, "B"));

        var runReference = Environment.GetEnvironmentVariable("QEP_REPORT_MEASURE_REFERENCE") != "0";
        var cases = new (string Name, MessagingReportApiTests.Fixture Fixture, DateTimeOffset Start, DateTimeOffset End)[]
        {
            ("A, 92 días", a, new DateTimeOffset(2026, 7, 29, 0, 0, 0, Bogota), Now),
            ("B, 92 días", b, new DateTimeOffset(2026, 7, 29, 0, 0, 0, Bogota), Now),
            ("A, 24 meses", a, new DateTimeOffset(2024, 10, 29, 0, 0, 0, Bogota), Now),
            // Corto y antiguo: la consulta lee los Reopened del tenant desde el inicio del rango hasta hoy, aunque el rango sea de un día.
            ("A, 1 día de hace 18 meses", a, new DateTimeOffset(2025, 4, 28, 0, 0, 0, Bogota), new DateTimeOffset(2025, 4, 29, 0, 0, 0, Bogota)),
        };

        var only = Environment.GetEnvironmentVariable("QEP_REPORT_MEASURE_CASES");
        foreach (var (name, fixture, start, end) in cases)
        {
            if (only is { Length: > 0 } && !only.Split(';').Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            if (Environment.GetEnvironmentVariable("QEP_REPORT_MEASURE_EXPLAIN") == "1")
            {
                Say($"{name}: EXPLAIN (ANALYZE, BUFFERS) de SessionsSql, sin JIT");
                Say(await ExplainAsync(connectionString, fixture.Tenant.TenantId, start.ToUniversalTime(), end.ToUniversalTime()));
            }

            var window = new ReportWindow(
                DateOnly.FromDateTime(start.Date), DateOnly.FromDateTime(end.ToOffset(Bogota).Date).AddDays(-1), start.ToUniversalTime(), end.ToUniversalTime());
            using var scope = fixture.Factory.Services.CreateScope();
            var source = (MessagingReportSource)scope.ServiceProvider.GetRequiredService<IMessagingReportSource>();
            var dbContext = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();

            var clock = Stopwatch.StartNew();
            var data = await source.LoadAsync(fixture.Tenant.TenantId, window, null, Now, Ct);
            Say($"{name}: LoadAsync {clock.Elapsed.TotalSeconds:F1} s, {data.Sessions.Count} sesiones, {data.NewContacts.Count} contactos nuevos");

            if (!runReference)
            {
                continue;
            }

            // Las dos consultas de sesiones solas, por el mismo camino y alternadas, para que la caché no favorezca a ninguna.
            var reference = new List<ReferenceRow>();
            for (var round = 1; round <= (end - start <= TimeSpan.FromDays(1) ? 3 : 1); round++)
            {
                clock.Restart();
                await SessionRowsAsync(dbContext, MessagingReportSource.SessionsSql, fixture.Tenant.TenantId, window);
                var newTime = clock.Elapsed;
                clock.Restart();
                reference = await SessionRowsAsync(dbContext, ReferenceSessionsSql, fixture.Tenant.TenantId, window);
                Say($"{name}: ronda {round}, sesiones nueva {newTime.TotalMilliseconds:F0} ms, referencia (cinco LATERAL por sesión) {clock.Elapsed.TotalMilliseconds:F0} ms, {reference.Count} sesiones");
            }

            var current = data.Sessions.Select(Key).Order(StringComparer.Ordinal).ToList();
            var expected = reference.Select(Key).Order(StringComparer.Ordinal).ToList();
            var missing = expected.Except(current).Take(3).ToList();
            var extra = current.Except(expected).Take(3).ToList();
            Say($"{name}: iguales fila a fila = {current.SequenceEqual(expected)}; faltan {string.Join(" ; ", missing)}; sobran {string.Join(" ; ", extra)}");
            Assert.Equal(expected, current);
        }

        if (Environment.GetEnvironmentVariable("QEP_REPORT_MEASURE_OUT") is { Length: > 0 } output)
        {
            await File.WriteAllTextAsync(output, log.ToString(), Ct);
        }
    }

    /// <summary>
    /// En su propia transacción, sin JIT como el reporte, pero sin sus topes: el corte de 45 s de <c>ReadAsync</c> perdería la comparación.
    /// </summary>
    private static async Task<List<ReferenceRow>> SessionRowsAsync(MessagingDbContext dbContext, string sql, Guid tenantId, ReportWindow window)
    {
        var database = dbContext.Database;
        var previousTimeout = database.GetCommandTimeout();
        database.SetCommandTimeout(0);
        try
        {
            await using var transaction = await database.BeginTransactionAsync(Ct);
            await database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY; SET LOCAL jit = off; SET LOCAL statement_timeout = 0", Ct);
            return await database.SqlQuery<ReferenceRow>(
                FormattableStringFactory.Create(sql, tenantId, window.StartUtc, window.EndExclusiveUtc, null)).ToListAsync(Ct);
        }
        finally
        {
            database.SetCommandTimeout(previousTimeout);
        }
    }

    /// <summary>
    /// Spec 2026-12-03 T-5: qué tiempo de espera rige de verdad. Npgsql lo aplica a cada lectura del socket, no a la consulta entera: una
    /// consulta que tarda más que el tiempo de espera pero va mandando filas termina bien, y una que calla ese tiempo se cancela.
    /// </summary>
    [Fact(Skip = Off, SkipUnless = nameof(Enabled))]
    public async Task ProbeTheEffectiveCommandTimeout()
    {
        await using var lease = await RentAsync();
        var factory = FactoryFor(lease.Database.GetConnectionString());
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<MessagingDbContext>().Database;
        var timeout = database.GetCommandTimeout() ?? new NpgsqlConnectionStringBuilder(database.GetConnectionString()).CommandTimeout;
        TestContext.Current.TestOutputHelper?.WriteLine($"Tiempo de espera del DbContext de la app: {timeout} s");

        await using var connection = new NpgsqlConnection(lease.Database.GetConnectionString());
        await connection.OpenAsync(Ct);

        // Ocho segundos en total, con una fila de más de 8 KB cada medio segundo (Postgres manda el búfer cuando se llena): no vence.
        var clock = Stopwatch.StartNew();
        await using (var streaming = new NpgsqlCommand("SELECT repeat('x', 9000), pg_sleep(0.5) FROM generate_series(1, 16)", connection) { CommandTimeout = 5 })
        await using (var reader = await streaming.ExecuteReaderAsync(Ct))
        {
            var rows = 0;
            while (await reader.ReadAsync(Ct))
            {
                rows++;
            }

            Assert.Equal(16, rows);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Con filas cada 0,5 s y 5 s de espera: terminó bien en {clock.Elapsed.TotalSeconds:F1} s");

        // Ocho segundos callado: vence a los 5.
        clock.Restart();
        await using var silent = new NpgsqlCommand("SELECT pg_sleep(8)", connection) { CommandTimeout = 5 };
        var failure = await Record.ExceptionAsync(() => silent.ExecuteNonQueryAsync(Ct));
        Assert.NotNull(failure);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Callado 8 s con 5 s de espera: {failure.GetType().Name} / {failure.InnerException?.GetType().Name} a los {clock.Elapsed.TotalSeconds:F1} s");
    }

    private static string At(DateTimeOffset? value) => value?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) ?? "-";

    private static string Key(ReportSessionRow s) =>
        $"{s.ConversationId}|{s.ConnectionId}|{s.Channel}|{s.AssignedMemberId}|{At(s.SessionStart)}|{At(s.StartInboundAt)}|{At(s.FirstAnyOutboundAt)}|{At(s.FirstMemberOutboundAt)}|{s.FirstMemberId}|{At(s.FirstInboundEverAt)}";

    private static string Key(ReferenceRow s) =>
        $"{s.ConversationId}|{s.ConnectionId}|{s.Channel}|{s.AssignedMemberId}|{At(s.SessionStart)}|{At(s.StartInboundAt)}|{At(s.FirstAnyOutboundAt)}|{At(s.FirstMemberOutboundAt)}|{s.FirstMemberId}|{At(s.FirstInboundEverAt)}";

    private static string Fragment(string name, params object[] arguments)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var type = typeof(MessagingReportSource);
        return arguments.Length == 0
            ? (string)type.GetProperty(name, flags)!.GetValue(null)!
            : (string)type.GetMethod(name, flags)!.Invoke(null, arguments)!;
    }

    /// <summary>
    /// La consulta de sesiones como era antes de la reescritura (develop <c>c8bb2a813</c>): cinco <c>LATERAL</c> por sesión. Usa los mismos
    /// fragmentos del source (<c>SessionStarts</c>, <c>Reply</c>, <c>HumanReply</c>), leídos por reflexión para no abrirlos.
    /// </summary>
    private static string ReferenceSessionsSql => $$"""
        WITH starts AS ({{Fragment("SessionStarts")}}),
        sessions AS (
            SELECT s.*, e.at AS session_end
            FROM starts s
            LEFT JOIN LATERAL (
                SELECT min(r.created_at) AS at FROM messaging.messages r
                WHERE r.conversation_id = s.conversation_id AND r.tenant_id = {0} AND r.direction = 3 AND r.kind = 13
                  AND r.details->>'type' = 'Reopened' AND r.created_at > s.session_start
            ) e ON true
            WHERE {3}::text IS NULL OR s.channel = {3}::text
        )
        SELECT s.conversation_id AS "ConversationId", s.connection_id AS "ConnectionId", s.channel AS "Channel",
               s.assigned_member_id AS "AssignedMemberId", s.session_start AS "SessionStart",
               si.at AS "StartInboundAt", fo.at AS "FirstAnyOutboundAt", fm.at AS "FirstMemberOutboundAt",
               fm.member_id AS "FirstMemberId", fe.at AS "FirstInboundEverAt"
        FROM sessions s
        LEFT JOIN LATERAL (
            SELECT min(i.created_at) AS at FROM messaging.messages i
            WHERE i.conversation_id = s.conversation_id AND i.direction = 1 AND NOT i.imported AND i.kind <> {{(int)MessageKind.Reaction}}
              AND i.created_at >= s.session_start AND (s.session_end IS NULL OR i.created_at < s.session_end)
        ) si ON true
        LEFT JOIN LATERAL (
            SELECT min(o.created_at) AS at FROM messaging.messages o
            WHERE si.at IS NOT NULL AND o.conversation_id = s.conversation_id AND {{Fragment("Reply", "o")}}
              AND o.created_at > si.at AND (s.session_end IS NULL OR o.created_at < s.session_end)
        ) fo ON true
        LEFT JOIN LATERAL (
            SELECT o.created_at AS at, o.sent_by_member_id AS member_id FROM messaging.messages o
            WHERE si.at IS NOT NULL AND o.conversation_id = s.conversation_id AND {{Fragment("HumanReply", "o")}}
              AND o.created_at > si.at AND (s.session_end IS NULL OR o.created_at < s.session_end)
            ORDER BY o.created_at, o.id LIMIT 1
        ) fm ON true
        LEFT JOIN LATERAL (
            SELECT min(CASE WHEN i.imported THEN i.occurred_at ELSE i.created_at END) AS at FROM messaging.messages i
            WHERE i.conversation_id = s.conversation_id AND i.direction = 1
        ) fe ON true
        """;

    /// <summary>El plan de <see cref="MessagingReportSource.SessionsSql"/> con los mismos parámetros posicionales, sin JIT como en la app.</summary>
    private static async Task<string> ExplainAsync(string connectionString, Guid tenantId, DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        var sql = MessagingReportSource.SessionsSql.Replace("{0}", "$1", StringComparison.Ordinal).Replace("{1}", "$2", StringComparison.Ordinal)
            .Replace("{2}", "$3", StringComparison.Ordinal).Replace("{3}", "$4", StringComparison.Ordinal);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var off = new NpgsqlCommand("SET LOCAL jit = off", connection, transaction))
        {
            await off.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS) " + sql, connection, transaction) { CommandTimeout = 0 };
        command.Parameters.Add(new NpgsqlParameter { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter { Value = startUtc });
        command.Parameters.Add(new NpgsqlParameter { Value = endUtc });
        command.Parameters.Add(new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        var plan = new StringBuilder();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            plan.AppendLine(reader.GetString(0));
        }

        return plan.ToString();
    }

    private static async Task<string> DescribeAsync(string connectionString, Guid tenantId, string name)
    {
        var messages = await CountAsync(connectionString, "SELECT count(*) FROM messaging.messages WHERE tenant_id = @t", ("t", tenantId));
        var conversations = await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", tenantId));
        var longest = await CountAsync(connectionString,
            "SELECT coalesce(max(n), 0) FROM (SELECT count(*) AS n FROM messaging.messages WHERE tenant_id = @t GROUP BY conversation_id) x", ("t", tenantId));
        var reopened = await CountAsync(connectionString,
            "SELECT count(*) FROM messaging.messages WHERE tenant_id = @t AND direction = 3 AND details->>'type' = 'Reopened'", ("t", tenantId));
        return $"{name}: {messages} mensajes, {conversations} conversaciones, hilo más largo {longest}, {reopened} Reopened";
    }

    /// <summary>
    /// Conversaciones con episodios repartidos en su vida (hasta 400 días, dentro de 48 meses): entrante (4 % reacción), 50 % repregunta,
    /// 40 % bot, 85 % asesor (5 % plantilla automática, 2 % fallido), 10 % eco, 40 % «gracias», 50 % resuelta, y desde el segundo, 50 %
    /// <c>Reopened</c> en el mismo instante que su entrante (H-3). Una de cada 2 000 tiene entre 300 y 1 000 episodios; 5 % las abre una
    /// campaña; 1 % es importada (la primera mitad de su historia, importada) y 1 % nació de un eco.
    /// </summary>
    private static async Task SeedAsync(MessagingReportApiTests.Fixture f, int conversations, double seed)
    {
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var campaign = await CampaignAsync(f, laura);
        await TemplateAsync(f, "qep_cobro", "BillingReminder");

        await using var connection = new NpgsqlConnection(f.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT setseed(@seed);

            CREATE TEMP TABLE gc AS
            SELECT n, gen_random_uuid() AS id, @now::timestamptz - random() * interval '1461 days' AS c0,
                   CASE WHEN n % 2000 = 0 THEN 300 + (random() * 700)::int ELSE greatest(1, floor(exp(random() * ln(60)))::int) END AS eps,
                   random() AS life
            FROM generate_series(1, @n) n;

            INSERT INTO messaging.conversations (id, tenant_id, connection_id, channel, user_id, wa_id, profile_name, status, unread_count,
                                                 last_activity_at, created_at, updated_at, version, assigned_member_id, assigned_at,
                                                 imported, started_by_echo)
            SELECT id, @t, @c, 'WhatsApp', NULL, '57' || @line || lpad(n::text, 9, '0'), 'Cliente ' || n, 'Open', 0, c0, c0, c0, 1,
                   CASE WHEN n % 3 = 0 THEN @member END, CASE WHEN n % 3 = 0 THEN c0 END, n % 100 = 7, n % 100 = 13
            FROM gc;

            CREATE TEMP TABLE ge AS
            SELECT gc.id AS conv, gc.n, k, gc.c0,
                   gc.c0 + (k - 1) * (least(gc.life * interval '400 days', @now::timestamptz - gc.c0) / gc.eps) AS at,
                   gc.c0 + least(gc.life * interval '400 days', @now::timestamptz - gc.c0) / 2 AS half,
                   random() AS r1, random() AS r2, random() AS r3, random() AS r4, random() AS r5, random() AS r6, random() AS r7
            FROM gc CROSS JOIN LATERAL generate_series(1, gc.eps) k;

            CREATE TEMP TABLE gm AS
            SELECT conv, n, at, half, x.*
            FROM ge CROSS JOIN LATERAL (VALUES
                (k > 1 AND r6 < 0.5, interval '0', 3::smallint, 13::smallint, 2::smallint, 1::smallint, '{"type":"Reopened"}', false),
                (true, interval '0', 1::smallint, CASE WHEN r7 < 0.04 THEN 9 ELSE 1 END::smallint, 1::smallint, 1::smallint, NULL, false),
                (r1 < 0.5, interval '40 seconds', 1::smallint, 1::smallint, 1::smallint, 1::smallint, NULL, false),
                (r2 < 0.4, interval '1 minute', 2::smallint, 1::smallint, 1::smallint, 2::smallint, NULL, false),
                (r3 < 0.85, interval '2 minutes' + r4 * interval '118 minutes', 2::smallint, CASE WHEN r4 < 0.05 THEN 11 ELSE 1 END::smallint,
                    CASE WHEN r4 BETWEEN 0.05 AND 0.07 THEN 4 ELSE 1 END::smallint, 1::smallint,
                    CASE WHEN r4 < 0.05 THEN '{"template":{"name":"qep_cobro","language":"es"}}' END, true),
                (r3 >= 0.85 AND r1 < 0.67, interval '10 minutes', 2::smallint, 1::smallint, 1::smallint, 1::smallint, NULL, false),
                (r5 < 0.4, interval '130 minutes', 1::smallint, 1::smallint, 1::smallint, 1::smallint, NULL, false),
                (r2 >= 0.5, interval '180 minutes', 3::smallint, 13::smallint, 2::smallint, 1::smallint, '{"type":"Resolved"}', false)
            ) AS x(present, offset_by, direction, kind, status, sent_by_kind, details, by_member)
            WHERE x.present;

            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, details,
                                            sent_by_member_id, sent_by_kind, sent_by_chatbot_id, created_at, imported)
            SELECT gen_random_uuid(), conv, @t, @c, at + offset_by - interval '2 seconds', direction, kind, status, 'hola', details::jsonb,
                   CASE WHEN by_member THEN @member END, sent_by_kind, CASE WHEN sent_by_kind = 2 THEN @bot END,
                   -- Lo importado llega todo junto, a la hora de la importación (la mitad de la vida), con su occurred_at real.
                   CASE WHEN n % 100 = 7 AND at + offset_by < half THEN half ELSE at + offset_by END,
                   n % 100 = 7 AND at + offset_by < half
            FROM gm
            ORDER BY at + offset_by;

            CREATE TEMP TABLE gcampaign AS
            SELECT gc.id AS conv, gen_random_uuid() AS message, gc.c0 - interval '1 second' AS at
            FROM gc WHERE n % 20 = 0 AND n % 2000 <> 0;

            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, details,
                                            sent_by_member_id, sent_by_kind, created_at)
            SELECT message, conv, @t, @c, at, 2, 11, 1, 'promo', '{"template":{"name":"promo","language":"es"}}'::jsonb, @member, 1, at
            FROM gcampaign;

            INSERT INTO messaging.campaign_recipients (id, campaign_id, tenant_id, customer_id, customer_name, wa_id, status, message_id, conversation_id,
                                                       attempts, next_attempt_at, retry_count)
            SELECT gen_random_uuid(), @campaign, @t, gen_random_uuid(), 'Cliente', '573000000000', 'Sent', message, conv, 0, at, 0
            FROM gcampaign;

            DROP TABLE gc, ge, gm, gcampaign;
            """,
            connection)
        { CommandTimeout = 0 };
        command.Parameters.AddWithValue("seed", seed);
        command.Parameters.AddWithValue("now", Now);
        command.Parameters.AddWithValue("n", conversations);
        command.Parameters.AddWithValue("t", f.Tenant.TenantId);
        command.Parameters.AddWithValue("c", f.Connection);
        command.Parameters.AddWithValue("line", f.Tenant.TenantId.ToString()[..2]);
        command.Parameters.AddWithValue("member", laura);
        command.Parameters.AddWithValue("bot", Guid.CreateVersion7());
        command.Parameters.AddWithValue("campaign", campaign);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // EF materializa por nombre de columna, como SessionRow del source (que es privado).
    private sealed class ReferenceRow
    {
        public Guid ConversationId { get; set; }
        public Guid ConnectionId { get; set; }
        public string Channel { get; set; } = string.Empty;
        public Guid? AssignedMemberId { get; set; }
        public DateTimeOffset SessionStart { get; set; }
        public DateTimeOffset? StartInboundAt { get; set; }
        public DateTimeOffset? FirstAnyOutboundAt { get; set; }
        public DateTimeOffset? FirstMemberOutboundAt { get; set; }
        public Guid? FirstMemberId { get; set; }
        public DateTimeOffset? FirstInboundEverAt { get; set; }
    }
}
