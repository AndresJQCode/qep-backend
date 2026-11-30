using System.Globalization;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Npgsql;
using Respawn;
using Respawn.Graph;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// Un pool de pares base + host para las pruebas de integracion (spec 2026-11-29, pool de host y base). Arrancar un host con
/// todos sus <c>IHostedService</c> era la mayor parte del tiempo de cada prueba; aca cada par se crea una sola vez por ensamblado
/// (una base clonada de la plantilla y un <see cref="CustomersApiHarness.QepApiFactory"/> sin workers), se presta a una prueba y,
/// al devolverlo, se limpia y queda listo para la siguiente.
///
/// <para><b>Crecimiento.</b> Hasta <see cref="Capacity"/> pares para las pruebas, el <c>MaxParallelThreads</c> del ensamblado.
/// Se crea un par solo si no hay uno libre y hay cupo; si no, se espera uno libre, a lo sumo <see cref="WaitLimit"/>, y la
/// espera vencida lanza con el estado del pool. Los libres se reusan en orden LIFO: el ultimo devuelto es el siguiente prestado,
/// asi que hay menos pares vivos y las pruebas del pool ven el mismo par de nuevo.</para>
///
/// <para><b>Fixtures de clase.</b> <see cref="RentForClassAsync"/> (<c>SharedCustomersHost</c>) toma su par fuera del cupo: la
/// clase lo tiene durante toda su corrida, y si contara, diez fixtures dejarian 6 pares para las pruebas, y dieciseis trabarian el
/// pool (cada clase necesita el suyo mas el de la prueba en curso). Son los mismos hosts que habia antes del pool: uno por
/// fixture. Al devolverlo, el par queda libre para cualquiera si el pool tiene menos de <see cref="Capacity"/> pares para las
/// pruebas; si no, sobra y se cierra (se dispone el host y se borra la base), asi el tope vuelve a valer.</para>
///
/// <para><b>Limpieza al devolver</b>, en este orden: (1) <c>NpgsqlConnection.ClearPool</c> de la base; (2) Respawn borra todas
/// las tablas de todos los esquemas menos las sembradas (ver <see cref="PoolSchema"/>), con <c>DELETE</c> en el orden de las FK y
/// con <c>lock_timeout</c> para que una transaccion que quedo abierta haga fallar la limpieza en vez de colgarla; (3) cada
/// secuencia vuelve al valor que trae la plantilla; (4) las caches del host se invalidan (inventario abajo). Si algo de eso lanza,
/// el par se descarta (se dispone el host y se borra la base) y la prueba que lo devolvia no falla: su resultado ya esta dado.</para>
///
/// <para><b>Linea base al prestar.</b> Antes de entregar un par se cuentan las filas de todas las tablas: las que la limpieza
/// vacia tienen que estar en 0, las sembradas con las filas del inventario, y la huella del esquema igual a la de la plantilla
/// (un trigger o una funcion que una prueba creo y no borro no lo deshace ninguna limpieza). Si no, el par se descarta y la prueba que lo pide
/// falla con el nombre de la tabla y el de la prueba que lo devolvio: una limpieza incompleta se ve como error, no como una prueba
/// que pasa por suerte.</para>
///
/// <para><b>Inventario de caches del host</b> (singletons con estado, revisados en <c>src/</c> el 2026-11-29):</para>
/// <list type="bullet">
/// <item><c>MemoryPermissionCache</c> (Bootstrapper, area de permisos de Valkey apagada): entradas por (usuario, tenant) que
/// sirven mientras la version del tenant no cambie. Se invalida con <c>ITenantAccessVersion.BumpAsync</c> de
/// <see cref="CustomersApiHarness.TenantId"/> y <see cref="CustomersApiHarness.OtherTenantId"/>, los tenants fijos de estas
/// pruebas; los demas tenants de las pruebas son ids nuevos por prueba y no se repiten.</item>
/// <item><c>IMemoryCache</c> compartido (<c>AddMemoryCache</c> de Messaging, Automations y Siigo): el modulo del tenant
/// (<c>WebhookRouting</c>, <c>AutomationsModuleStatus</c>, <c>AiModuleStatus</c>), las rutas de webhook, la decision de alertas
/// del hub (<c>AppHubMessagingAlertSink</c>) y lo que cachee <c>SiigoApiClient</c>. Se vacia entero con
/// <c>MemoryCache.Clear()</c>.</item>
/// <item><c>MemorySessionCache</c> (sesiones de Identity por hash del token): no afecta a Customers. Las pruebas autentican con
/// el stub por headers, que no crea sesiones, y un token nuevo nunca repite hash.</item>
/// <item><c>MemoryLegalParameterCache</c> (parametros legales de RRHH): ninguna prueba de Customers los lee.</item>
/// <item>Presencia y tiempo real (<c>LocalRealtimePresence</c>, <c>AppHubConnections</c>, <c>AppHubDispatcher</c>,
/// <c>MessagingPresence</c>): por conexion del hub; ninguna prueba de Customers abre el hub.</item>
/// <item><c>SiigoTokenCache</c>: tokens de Siigo por tenant; ninguna prueba de Customers llama a Siigo.</item>
/// <item><c>QueueGauges</c>, <c>SiigoMetrics</c>, <c>ValkeyQueueDoorbell</c>, <c>ExternalApiCallLogChannel</c>: metricas, timbres y
/// la cola del log de la API externa; no cambian ninguna respuesta (y los workers que los leen no corren en el pool).</item>
/// <item><c>CachingSupportHtmlSanitizer</c> y <c>ColombianHolidays</c>: funciones puras memoizadas; la misma entrada da la misma
/// salida en cualquier base.</item>
/// <item><c>TenantModules</c>, <c>TenantProviders</c>, <c>MembershipDirectory</c>: memoizan dentro del scope del request, no
/// entre requests.</item>
/// </list>
/// </summary>
internal static class CustomersTestPool
{
    /// <summary>El tope de pares vivos para las pruebas, sin contar los que tienen prestados los fixtures de clase: el
    /// <c>MaxParallelThreads</c> del ensamblado (CustomersApiHarness.cs).</summary>
    public const int Capacity = 16;

    private static readonly Lock Gate = new();
    private static readonly Stack<Pair> Free = new();

    // Un resultado null es «te toca un cupo, crea tu par»: lo da un descarte, para que el par lo cree la prueba que lo espera y
    // no una tarea suelta fuera de su contexto.
    private static readonly Queue<TaskCompletionSource<Pair?>> Waiters = new();

    private static int _live;
    private static int _heldByClasses;
    private static int _created;
    private static int _discarded;
    private static int _failNextCleanup;
    private static Task<PoolSchema>? _schema;

    /// <summary>Lo que una prueba espera un par antes de fallar con el estado del pool: con el cupo lleno, un par vuelve en lo
    /// que dura una prueba (segundos), asi que cinco minutos solo se cumplen si algo retiene los pares.</summary>
    internal static TimeSpan WaitLimit { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Cuantos pares se crearon desde que arranco el ensamblado, descartados incluidos. Solo para las pruebas.</summary>
    internal static int CreatedPairs => Volatile.Read(ref _created);

    /// <summary>Cuantos pares se descartaron (limpieza o linea base fallida). Solo para las pruebas.</summary>
    internal static int DiscardedPairs => Volatile.Read(ref _discarded);

    /// <summary>Hace fallar la limpieza del siguiente par que se devuelva. Solo para las pruebas.</summary>
    internal static void FailNextCleanupForTests() => Interlocked.Exchange(ref _failNextCleanup, 1);

    public static Task<PooledLease> RentAsync() => RentAsync(heldByClass: false);

    /// <summary>El par de un fixture de clase, fuera del cupo de las pruebas (ver «Fixtures de clase» arriba).</summary>
    public static Task<PooledLease> RentForClassAsync() => RentAsync(heldByClass: true);

    private static async Task<PooledLease> RentAsync(bool heldByClass)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Pair pair;
        using (TestPhaseTiming.Measure("rent"))
        {
            pair = await TakeAsync(heldByClass, cancellationToken);
        }

        try
        {
            await pair.VerifyBaselineAsync(await SchemaAsync());
        }
        catch (Exception exception)
        {
            await DiscardQuietlyAsync(pair, heldByClass, exception.Message);
            throw;
        }

        return new PooledLease(pair, heldByClass);
    }

    internal static async ValueTask ReturnAsync(Pair pair, bool heldByClass)
    {
        // Un fixture de clase (SharedCustomersHost) devuelve el par sin prueba en curso: queda el nombre de la clase.
        pair.LastTest = TestContext.Current.Test?.TestDisplayName ?? TestContext.Current.TestClass?.TestClassName;
        try
        {
            if (Interlocked.Exchange(ref _failNextCleanup, 0) == 1)
            {
                throw new InvalidOperationException("Cleanup failure requested by a test (FailNextCleanupForTests).");
            }

            await pair.CleanAsync(await SchemaAsync());
        }
#pragma warning disable CA1031 // Cualquier falla de la limpieza descarta el par; no se propaga para no tapar el resultado de la prueba.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            await DiscardQuietlyAsync(pair, heldByClass, exception.Message);
            return;
        }

        var surplus = false;
        lock (Gate)
        {
            if (heldByClass)
            {
                _heldByClasses--;
            }

            var handed = false;
            while (!handed && Waiters.Count > 0)
            {
                handed = Waiters.Dequeue().TrySetResult(pair);
            }

            if (!handed)
            {
                // Un par que una clase creo fuera del cupo deja al pool con mas de Capacity pares de pruebas cuando vuelve: ese
                // sobrante se cierra, o el tope dejaria de valer para siempre.
                surplus = _live - _heldByClasses > Capacity;
                if (surplus)
                {
                    _live--;
                }
                else
                {
                    Free.Push(pair);
                }
            }

            GrantSlotsLocked();
        }

        if (surplus)
        {
            // No es un descarte: el par estaba sano, solo sobraba.
            await DisposeQuietlyAsync(pair, "a surplus pair");
        }
    }

    private static async Task<Pair> TakeAsync(bool heldByClass, CancellationToken cancellationToken)
    {
        TaskCompletionSource<Pair?>? waiter = null;
        lock (Gate)
        {
            if (Free.Count > 0)
            {
                if (heldByClass)
                {
                    _heldByClasses++;
                }

                return Free.Pop();
            }

            if (heldByClass || _live - _heldByClasses < Capacity)
            {
                _live++;
                if (heldByClass)
                {
                    _heldByClasses++;
                }
            }
            else
            {
                waiter = new TaskCompletionSource<Pair?>(TaskCreationOptions.RunContinuationsAsynchronously);
                Waiters.Enqueue(waiter);
            }
        }

        if (waiter is not null)
        {
            Pair? handed;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(WaitLimit);
            await using (limit.Token.Register(() => waiter.TrySetCanceled(limit.Token)))
            {
                try
                {
                    handed = await waiter.Task;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"No pooled pair came back in {WaitLimit.TotalSeconds:0} s: {DescribeState(timedOutWaiters: 1)}. "
                        + "Something holds the pairs: "
                        + "a lease that is never disposed, or more class fixtures than the pool can serve.");
                }
            }

            if (handed is not null)
            {
                return handed;
            }
        }

        // El cupo ya es de esta prueba (lo reservo arriba o se lo paso un descarte).
        try
        {
            return await CreatePairAsync();
        }
        catch
        {
            ReleaseSlot(heldByClass);
            throw;
        }
    }

    // timedOutWaiters: la espera que vencio ya se cancelo, pero cuenta como una de las que esperaban.
    private static string DescribeState(int timedOutWaiters)
    {
        lock (Gate)
        {
            var waiting = Waiters.Count(waiter => !waiter.Task.IsCompleted) + timedOutWaiters;
            return $"live={_live}, free={Free.Count}, waiters={waiting}, "
                + $"heldByClasses={_heldByClasses}, capacity={Capacity}";
        }
    }

    private static async Task<Pair> CreatePairAsync()
    {
        var database = await CustomersApiHarness.StartDatabaseAsync();
        var factory = new CustomersApiHarness.QepApiFactory(database.GetConnectionString(), hostedServices: false);
        try
        {
            // Calienta el host: arranca aca, una vez, y no en la primera peticion de la prueba que lo recibe.
            using (factory.CreateClient())
            {
            }

            await EnsureSchemaAsync(database.GetConnectionString());
        }
        catch (Exception exception)
        {
            await DisposeQuietlyAsync(new Pair(database, factory), $"a pair that failed to start ({exception.Message})");
            throw;
        }

        Interlocked.Increment(ref _created);
        return new Pair(database, factory);
    }

    private static Task<PoolSchema> EnsureSchemaAsync(string connectionString)
    {
        lock (Gate)
        {
            if (_schema is null || _schema.IsFaulted || _schema.IsCanceled)
            {
                // Se arma sobre la base de un par recien creado: nadie la toco todavia, asi que es la plantilla tal como la deja un
                // arranque del host.
                _schema = PoolSchema.BuildAsync(connectionString);
            }

            return _schema;
        }
    }

    private static Task<PoolSchema> SchemaAsync()
    {
        lock (Gate)
        {
            return _schema ?? throw new InvalidOperationException("The pool schema is built with the first pair.");
        }
    }

    // Descarta sin lanzar: lo llama un catch que ya tiene su excepcion (la de la limpieza o la de la linea base), y una falla
    // al disponer el host o borrar la base no puede taparla. Cada descarte se cuenta y se emite como fase «discard».
    private static async Task DiscardQuietlyAsync(Pair pair, bool heldByClass, string reason)
    {
        var total = Interlocked.Increment(ref _discarded);
        TestContext.Current.SendDiagnosticMessage(
            $"customers-test-pool: discarded the pair returned by {pair.LastTest ?? "-"} (discards so far: {total}): {reason}");
        using (TestPhaseTiming.Measure("discard"))
        {
            await DisposeQuietlyAsync(pair, "a discarded pair");
        }

        ReleaseSlot(heldByClass);
    }

    private static async Task DisposeQuietlyAsync(Pair pair, string what)
    {
        try
        {
            await pair.DisposeAsync();
        }
#pragma warning disable CA1031 // Un host o una base que no se dejan cerrar no cambian el resultado de ninguna prueba.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TestContext.Current.SendDiagnosticMessage(
                $"customers-test-pool: could not dispose {what}: {exception.GetType().Name}: {exception.Message}");
        }
    }

    // Un par menos: el cupo se libera y, si alguien espera y cabe, pasa a el (crea su par).
    private static void ReleaseSlot(bool heldByClass)
    {
        lock (Gate)
        {
            _live--;
            if (heldByClass)
            {
                _heldByClasses--;
            }

            GrantSlotsLocked();
        }
    }

    // Con Gate tomado: le da un cupo a cada prueba que espera mientras quepa en Capacity (los pares de las clases no cuentan).
    private static void GrantSlotsLocked()
    {
        while (Waiters.Count > 0 && _live - _heldByClasses < Capacity)
        {
            if (Waiters.Dequeue().TrySetResult(null))
            {
                _live++;
            }
        }
    }

    internal sealed class Pair(CustomersApiHarness.TestDatabase database, CustomersApiHarness.QepApiFactory factory)
    {
        private static readonly Guid[] FixedTenants =
            [Guid.Parse(CustomersApiHarness.TenantId), Guid.Parse(CustomersApiHarness.OtherTenantId)];

        public CustomersApiHarness.TestDatabase Database { get; } = database;

        public CustomersApiHarness.QepApiFactory Factory { get; } = factory;

        /// <summary>La prueba que devolvio el par por ultima vez: la que hay que mirar si la linea base falla.</summary>
        public string? LastTest { get; set; }

        public async Task CleanAsync(PoolSchema schema)
        {
            using var phase = TestPhaseTiming.Measure("cleanup");
            var connectionString = Database.GetConnectionString();
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));

            await using (var connection = new NpgsqlConnection(CleanupConnectionString(connectionString)))
            {
                await connection.OpenAsync(CancellationToken.None);
                await schema.Respawner.ResetAsync(connection);
                if (schema.RestoreSequencesSql.Length > 0)
                {
                    await using var command = new NpgsqlCommand(schema.RestoreSequencesSql, connection);
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }

            if (Factory.Services.GetService<IMemoryCache>() is MemoryCache memoryCache)
            {
                memoryCache.Clear();
            }

            var accessVersion = Factory.Services.GetRequiredService<ITenantAccessVersion>();
            foreach (var tenant in FixedTenants)
            {
                await accessVersion.BumpAsync(tenant, CancellationToken.None);
            }
        }

        public async Task VerifyBaselineAsync(PoolSchema schema)
        {
            var counts = await PoolSchema.CountRowsAsync(CleanupConnectionString(Database.GetConnectionString()), schema.BaselineSql);
            var unexpected = counts
                .Where(count => count.Value != schema.Baseline.GetValueOrDefault(count.Key))
                .Select(count => $"{count.Key} ({count.Value}, expected {schema.Baseline.GetValueOrDefault(count.Key)})")
                .ToList();
            if (unexpected.Count > 0)
            {
                throw new InvalidOperationException(
                    $"A pooled database is not at its baseline: {string.Join(", ", unexpected)}. "
                    + $"It was last returned by {LastTest ?? "-"}: the cleanup does not undo what that test left.");
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Factory.DisposeAsync();
            }
            finally
            {
                await Database.DisposeAsync();
            }
        }

        // Sin pool (no deja conexiones con estos timeouts para el host) y con lock_timeout: una transaccion que la prueba dejo
        // abierta hace fallar la limpieza en vez de colgarla.
        private static string CleanupConnectionString(string connectionString) =>
            new NpgsqlConnectionStringBuilder(connectionString)
            {
                Pooling = false,
                ApplicationName = "customers-test-pool",
                Options = "-c lock_timeout=10000 -c statement_timeout=120000",
            }.ConnectionString;
    }

    /// <summary>
    /// Lo que la limpieza necesita saber de la base, armado una vez sobre la base de un par recien creado: las tablas que la
    /// plantilla trae sembradas (geografia, parametros legales, historiales de migracion…), con sus filas; el
    /// <see cref="Respawner"/> que borra las demas; el SQL que devuelve las secuencias a su valor de la plantilla; y la huella del
    /// esquema (triggers, funciones, restricciones, relaciones y columnas), porque Respawn borra filas y no deshace un
    /// <c>CREATE TRIGGER</c> que una prueba deje puesto.
    /// </summary>
    internal sealed class PoolSchema(
        Respawner respawner,
        string baselineSql,
        IReadOnlyDictionary<string, long> baseline,
        string restoreSequencesSql)
    {
        // Las claves con «:» no son tablas: una tabla es esquema.tabla.
        private const string FingerprintSql =
            """
            SELECT 'schema:triggers', count(*) FROM pg_trigger WHERE NOT tgisinternal
            UNION ALL
            SELECT 'schema:functions', count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
            UNION ALL
            SELECT 'schema:constraints', count(*) FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
            UNION ALL
            SELECT 'schema:relations', count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_toast%'
                  AND n.nspname NOT LIKE 'pg\_temp%'
            UNION ALL
            SELECT 'schema:columns', count(*) FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE a.attnum > 0 AND NOT a.attisdropped AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND n.nspname NOT LIKE 'pg\_toast%' AND n.nspname NOT LIKE 'pg\_temp%'
            """;

        public Respawner Respawner { get; } = respawner;

        /// <summary>Cuenta las filas de cada tabla (las particiones cuentan en su tabla raiz) y la huella del esquema.</summary>
        public string BaselineSql { get; } = baselineSql;

        /// <summary>Lo que <see cref="BaselineSql"/> tiene que dar en un par listo: las filas de las tablas sembradas, por
        /// <c>esquema.tabla</c> (las que faltan valen 0), y la huella del esquema.</summary>
        public IReadOnlyDictionary<string, long> Baseline { get; } = baseline;

        public string RestoreSequencesSql { get; } = restoreSequencesSql;

        public static async Task<PoolSchema> BuildAsync(string connectionString)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(CancellationToken.None);

            var relations = new List<(string Schema, string Name, string? RootSchema, string? RootName)>();
            await using (var command = new NpgsqlCommand(
                """
                SELECT n.nspname, c.relname,
                       CASE WHEN c.relispartition THEN rn.nspname END,
                       CASE WHEN c.relispartition THEN r.relname END
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                LEFT JOIN pg_class r ON r.oid = pg_partition_root(c.oid)
                LEFT JOIN pg_namespace rn ON rn.oid = r.relnamespace
                WHERE c.relkind IN ('r', 'p')
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND n.nspname NOT LIKE 'pg\_toast%'
                  AND n.nspname NOT LIKE 'pg\_temp%'
                ORDER BY 1, 2
                """,
                connection))
            await using (var reader = await command.ExecuteReaderAsync(CancellationToken.None))
            {
                while (await reader.ReadAsync(CancellationToken.None))
                {
                    relations.Add((
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3)));
                }
            }

            var roots = relations.Where(relation => relation.RootName is null).ToList();
            var countSql = string.Join(
                "\nUNION ALL\n",
                roots.Select(relation =>
                    $"SELECT '{Key(relation.Schema, relation.Name).Replace("'", "''", StringComparison.Ordinal)}', count(*) "
                    + $"FROM {Quote(relation.Schema)}.{Quote(relation.Name)}"));
            var counts = await CountRowsAsync(connectionString, countSql);
            var seeded = counts.Where(count => count.Value > 0).ToDictionary(count => count.Key, count => count.Value);

            // Una particion se ignora junto con su raiz. El historial de migraciones de cada esquema siempre trae filas, pero se nombra
            // igual: borrarlo haria que el host quisiera volver a migrar.
            var ignored = relations
                .Where(relation =>
                    seeded.ContainsKey(Key(relation.RootSchema ?? relation.Schema, relation.RootName ?? relation.Name))
                    || relation.Name.Contains("migrations_history", StringComparison.OrdinalIgnoreCase)
                    || relation.Name.Equals("__EFMigrationsHistory", StringComparison.Ordinal))
                .Select(relation => new Table(relation.Schema, relation.Name))
                .ToArray();

            var respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
            {
                DbAdapter = DbAdapter.Postgres,
                SchemasToInclude = relations.Select(relation => relation.Schema).Distinct(StringComparer.Ordinal).ToArray(),
                TablesToIgnore = ignored,
                CommandTimeout = 120,
                // DELETE y no el TRUNCATE … CASCADE por defecto: casi todas las tablas estan vacias (DELETE no cuesta nada y TRUNCATE
                // recrea los archivos de cada una), y CASCADE vaciaria en silencio una tabla sembrada que apunte a una borrada.
                FormatDeleteStatement = table => $"DELETE FROM {table.GetFullName('"')};",
            });

            // Visible con -- xUnit.DiagnosticMessages=true: que tablas conserva la limpieza, por si una prueba depende de otra.
            TestContext.Current.SendDiagnosticMessage(
                $"customers-test-pool: {roots.Count} tables, {seeded.Count} kept as seeded: "
                + string.Join(", ", seeded.Select(count => $"{count.Key}={count.Value}")));

            var baselineSql = countSql + "\nUNION ALL\n" + FingerprintSql;
            var baseline = new Dictionary<string, long>(seeded, StringComparer.Ordinal);
            foreach (var entry in await CountRowsAsync(connectionString, FingerprintSql))
            {
                baseline[entry.Key] = entry.Value;
            }

            return new PoolSchema(respawner, baselineSql, baseline, await RestoreSequencesSqlAsync(connection));
        }

        public static async Task<Dictionary<string, long>> CountRowsAsync(string connectionString, string countSql)
        {
            var counts = new Dictionary<string, long>(StringComparer.Ordinal);
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(CancellationToken.None);
            await using var command = new NpgsqlCommand(countSql, connection);
            await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
            while (await reader.ReadAsync(CancellationToken.None))
            {
                counts[reader.GetString(0)] = reader.GetInt64(1);
            }

            return counts;
        }

        // Cada secuencia vuelve a como la trae la plantilla: sin usar, a su inicio (lo mismo que ALTER SEQUENCE … RESTART); usada
        // por una semilla, a su ultimo valor, para no chocar con las filas sembradas.
        private static async Task<string> RestoreSequencesSqlAsync(NpgsqlConnection connection)
        {
            var sql = new StringBuilder();
            await using var command = new NpgsqlCommand(
                "SELECT schemaname, sequencename, start_value, last_value FROM pg_sequences ORDER BY 1, 2", connection);
            await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
            while (await reader.ReadAsync(CancellationToken.None))
            {
                var name = $"{Quote(reader.GetString(0))}.{Quote(reader.GetString(1))}".Replace("'", "''", StringComparison.Ordinal);
                var restore = reader.IsDBNull(3)
                    ? $"SELECT setval('{name}', {reader.GetInt64(2).ToString(CultureInfo.InvariantCulture)}, false);"
                    : $"SELECT setval('{name}', {reader.GetInt64(3).ToString(CultureInfo.InvariantCulture)}, true);";
                sql.AppendLine(restore);
            }

            return sql.ToString();
        }

        private static string Key(string schema, string name) => $"{schema}.{name}";

        private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}

/// <summary>Un par prestado por <see cref="CustomersTestPool"/>. Al disponerlo, el par se limpia y vuelve al pool, o se descarta si
/// la limpieza falla.</summary>
internal sealed class PooledLease : IAsyncDisposable
{
    private readonly bool _heldByClass;
    private CustomersTestPool.Pair? _pair;

    internal PooledLease(CustomersTestPool.Pair pair, bool heldByClass)
    {
        _pair = pair;
        _heldByClass = heldByClass;
        Database = pair.Database;
        Factory = pair.Factory;
    }

    public CustomersApiHarness.TestDatabase Database { get; }

    public CustomersApiHarness.QepApiFactory Factory { get; }

    public ValueTask DisposeAsync()
    {
        var pair = Interlocked.Exchange(ref _pair, null);
        return pair is null ? ValueTask.CompletedTask : CustomersTestPool.ReturnAsync(pair, _heldByClass);
    }
}
