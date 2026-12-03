using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Npgsql;

namespace Qep.Testing;

/// <summary>
/// Un pool de pares base + host para las pruebas de integracion (spec 2026-11-29, pool de host y base). Arrancar un host con
/// todos sus <c>IHostedService</c> era la mayor parte del tiempo de cada prueba; aca cada par se crea una sola vez por ensamblado
/// (una base y una fabrica del harness, que la crea con <c>createPair</c> y sin workers), se presta a una prueba y, al devolverlo,
/// se limpia y queda listo para la siguiente. Nacio en Customers.IntegrationTests y vive aca para todos los harness: se compila
/// en cada proyecto que declara <c>&lt;UsesTestHostPool&gt;true&lt;/UsesTestHostPool&gt;</c> (<c>tests/Directory.Build.props</c>).
///
/// <para><b>Lo que pone el harness.</b> <c>createPair</c> crea la base (un clon de su plantilla, en su servidor compartido) y una
/// fabrica sin arrancar sobre ella, sin <c>IHostedService</c>; el pool la arranca, la limpia y, al descartarla, dispone la fabrica
/// y borra la base (<c>DROP DATABASE … WITH (FORCE)</c> desde la base <c>postgres</c> del mismo servidor). <c>fixedTenants</c>
/// son los tenants que las pruebas repiten (ver «Caches» abajo). <c>invalidateCaches</c> es para una cache del harness que el
/// pool no conoce; las del host ya las vacia el pool.</para>
///
/// <para><b>Crecimiento.</b> Hasta <see cref="Capacity"/> pares para las pruebas, el <c>MaxParallelThreads</c> del ensamblado.
/// Se crea un par solo si no hay uno libre y hay cupo; si no, se espera uno libre, a lo sumo <see cref="WaitLimit"/>, y la
/// espera vencida lanza con el estado del pool. Los libres se reusan en orden LIFO: el ultimo devuelto es el siguiente prestado,
/// asi que hay menos pares vivos y las pruebas del pool ven el mismo par de nuevo.</para>
///
/// <para><b>Fixtures de clase.</b> <see cref="RentForClassAsync"/> toma su par fuera del cupo: la clase lo tiene durante toda su
/// corrida, y si contara, diez fixtures dejarian 6 pares para las pruebas, y dieciseis trabarian el pool (cada clase necesita el
/// suyo mas el de la prueba en curso). Al devolverlo, el par queda libre para cualquiera si el pool tiene menos de
/// <see cref="Capacity"/> pares para las pruebas; si no, sobra y se cierra (se dispone el host y se borra la base), asi el tope
/// vuelve a valer.</para>
///
/// <para><b>Limpieza al devolver</b>, en este orden: (1) <c>NpgsqlConnection.ClearPool</c> de la base; (2) Respawn borra todas
/// las tablas de todos los esquemas menos las sembradas (ver <see cref="PoolSchema"/>), con <c>DELETE</c> en el orden de las FK,
/// con <c>session_replication_role = replica</c> (un trigger de inmutabilidad no frena la limpieza) y con <c>lock_timeout</c>
/// para que una transaccion que quedo abierta haga fallar la limpieza en vez de colgarla; (3) cada secuencia vuelve al valor que
/// trae la plantilla; (4) las caches del host se invalidan (inventario abajo) y despues <c>invalidateCaches</c>. Si algo de eso
/// lanza, el par se descarta (se dispone el host y se borra la base) y la prueba que lo devolvia no falla: su resultado ya esta
/// dado.</para>
///
/// <para><b>Linea base al prestar.</b> Antes de entregar un par se cuentan las filas de todas las tablas: las que la limpieza
/// vacia tienen que estar en 0, las sembradas con las filas del inventario y con el mismo contenido que al crear el par (un hash
/// por tabla: una fila sembrada editada no cambia la cuenta), y la huella del esquema igual a la de la plantilla (un trigger o una
/// funcion que una prueba creo y no borro no lo deshace ninguna limpieza). Si no, el par se descarta y la prueba que lo pide falla
/// con el nombre de la tabla y el de la prueba que lo devolvio: una limpieza incompleta se ve como error, no como una prueba que
/// pasa por suerte.</para>
///
/// <para><b>Descartes.</b> Cada descarte se cuenta en <see cref="TestHostPoolDiscards"/>, y la centinela
/// (<c>TestHostPoolSentinelTests.TheAssemblyEndsWithFewDiscards</c>, al final del ensamblado) falla si hubo mas de
/// <see cref="TestHostPoolDiscards.Tolerated"/> que ninguna prueba pidio: un pool que descarta en silencio es un host por prueba
/// que sigue en verde.</para>
///
/// <para><b>Caches del host</b> (singletons con estado, revisados en <c>src/</c> el 2026-11-29; el host es el mismo
/// <c>Program</c> en todos los harness):</para>
/// <list type="bullet">
/// <item><c>MemoryPermissionCache</c> (Bootstrapper, area de permisos de Valkey apagada): entradas por (usuario, tenant) que
/// sirven mientras la version del tenant no cambie. Se invalida con <c>ITenantAccessVersion.BumpAsync</c> de cada tenant de
/// <c>fixedTenants</c>; los demas tenants de las pruebas son ids nuevos por prueba y no se repiten.</item>
/// <item><c>IMemoryCache</c> compartido (<c>AddMemoryCache</c> de Messaging, Automations y Siigo): el modulo del tenant
/// (<c>WebhookRouting</c>, <c>AutomationsModuleStatus</c>, <c>AiModuleStatus</c>), las rutas de webhook, la decision de alertas
/// del hub (<c>AppHubMessagingAlertSink</c>) y lo que cachee <c>SiigoApiClient</c>. Se vacia entero con
/// <c>MemoryCache.Clear()</c>.</item>
/// <item><c>MemorySessionCache</c> (sesiones de Identity por hash del token): las pruebas que autentican con el stub por headers
/// no crean sesiones, y un token nuevo nunca repite hash.</item>
/// <item><c>MemoryLegalParameterCache</c> (parametros legales de RRHH): ninguna prueba de Customers los lee; un harness que si,
/// la invalida con <c>invalidateCaches</c>.</item>
/// <item>Presencia y tiempo real (<c>LocalRealtimePresence</c>, <c>AppHubConnections</c>, <c>AppHubDispatcher</c>,
/// <c>MessagingPresence</c>): por conexion del hub.</item>
/// <item><c>SiigoTokenCache</c>: tokens de Siigo por tenant.</item>
/// <item><c>QueueGauges</c>, <c>SiigoMetrics</c>, <c>ValkeyQueueDoorbell</c>, <c>ExternalApiCallLogChannel</c>: metricas, timbres y
/// la cola del log de la API externa; no cambian ninguna respuesta (y los workers que los leen no corren en el pool).</item>
/// <item><c>CachingSupportHtmlSanitizer</c> y <c>ColombianHolidays</c>: funciones puras memoizadas; la misma entrada da la misma
/// salida en cualquier base.</item>
/// <item><c>TenantModules</c>, <c>TenantProviders</c>, <c>MembershipDirectory</c>: memoizan dentro del scope del request, no
/// entre requests.</item>
/// </list>
/// </summary>
internal sealed class TestHostPool<TFactory>
    where TFactory : WebApplicationFactory<Program>
{
    private readonly Func<CancellationToken, Task<(string ConnectionString, TFactory Factory)>> _createPair;
    private readonly IReadOnlyList<Guid> _fixedTenants;
    private readonly Func<TFactory, Task>? _invalidateCaches;
    private readonly Lock _gate = new();
    private readonly Stack<Pair> _free = new();

    // Un resultado null es «te toca un cupo, crea tu par»: lo da un descarte, para que el par lo cree la prueba que lo espera y
    // no una tarea suelta fuera de su contexto.
    private readonly Queue<TaskCompletionSource<Pair?>> _waiters = new();

    private int _live;
    private int _heldByClasses;
    private int _created;
    private int _discarded;
    private int _failNextCleanup;
    private int _expectDiscard;
    private Task<PoolSchema>? _schema;

    /// <param name="createPair">Crea una base nueva (clon de la plantilla del harness) y una fabrica sin arrancar sobre ella, sin
    /// <c>IHostedService</c>. Devuelve la cadena de conexion de esa base y la fabrica.</param>
    /// <param name="fixedTenants">Los tenants que las pruebas del harness repiten: se les sube la version de acceso al limpiar,
    /// para que la cache de permisos no sirva lo resuelto en otro prestamo.</param>
    /// <param name="invalidateCaches">Lo que el harness tenga que invalidar ademas de las caches del host; null si nada.</param>
    /// <param name="capacity">El tope de pares para las pruebas: el <c>MaxParallelThreads</c> del ensamblado.</param>
    /// <param name="waitLimit">Lo que una prueba espera un par antes de fallar con el estado del pool.</param>
    public TestHostPool(
        Func<CancellationToken, Task<(string ConnectionString, TFactory Factory)>> createPair,
        IReadOnlyList<Guid> fixedTenants,
        Func<TFactory, Task>? invalidateCaches,
        int capacity,
        TimeSpan waitLimit)
    {
        ArgumentNullException.ThrowIfNull(createPair);
        ArgumentNullException.ThrowIfNull(fixedTenants);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _createPair = createPair;
        _fixedTenants = fixedTenants;
        _invalidateCaches = invalidateCaches;
        Capacity = capacity;
        WaitLimit = waitLimit;
    }

    /// <summary>El tope de pares vivos para las pruebas, sin contar los que tienen prestados los fixtures de clase.</summary>
    public int Capacity { get; }

    /// <summary>Lo que una prueba espera un par antes de fallar con el estado del pool: con el cupo lleno, un par vuelve en lo
    /// que dura una prueba (segundos), asi que cinco minutos solo se cumplen si algo retiene los pares.</summary>
    public TimeSpan WaitLimit { get; set; }

    /// <summary>Cuantos pares se crearon desde que arranco el ensamblado, descartados incluidos. Solo para las pruebas.</summary>
    public int CreatedPairs => Volatile.Read(ref _created);

    /// <summary>Cuantos pares se descartaron (limpieza o linea base fallida). Solo para las pruebas.</summary>
    public int DiscardedPairs => Volatile.Read(ref _discarded);

    /// <summary>Hace fallar la limpieza del siguiente par que se devuelva; ese descarte lo pidio la prueba y la centinela no lo
    /// cuenta. Solo para las pruebas.</summary>
    public void FailNextCleanupForTests()
    {
        Interlocked.Exchange(ref _expectDiscard, 1);
        Interlocked.Exchange(ref _failNextCleanup, 1);
    }

    /// <summary>El siguiente descarte lo provoca la prueba en curso (una linea base rota a proposito): la centinela
    /// (<see cref="TestHostPoolDiscards"/>) no lo cuenta. Solo para las pruebas del pool, que corren solas.</summary>
    public void ExpectDiscardForTests() => Interlocked.Exchange(ref _expectDiscard, 1);

    public Task<PooledLease<TFactory>> RentAsync() => RentAsync(heldByClass: false);

    /// <summary>El par de un fixture de clase, fuera del cupo de las pruebas (ver «Fixtures de clase» arriba).</summary>
    public Task<PooledLease<TFactory>> RentForClassAsync() => RentAsync(heldByClass: true);

    private async Task<PooledLease<TFactory>> RentAsync(bool heldByClass)
    {
        var cancellationToken = Xunit.TestContext.Current.CancellationToken;
        Pair pair;
        using (TestPhaseTiming.Measure("rent"))
        {
            pair = await TakeAsync(heldByClass, cancellationToken);
        }

        try
        {
            using (TestPhaseTiming.Measure("baseline"))
            {
                await pair.VerifyBaselineAsync(await SchemaAsync());
            }
        }
        catch (Exception exception)
        {
            await DiscardQuietlyAsync(pair, heldByClass, exception.Message);
            throw;
        }

        return new PooledLease<TFactory>(this, pair, heldByClass);
    }

    internal async ValueTask ReturnAsync(Pair pair, bool heldByClass)
    {
        // Un fixture de clase devuelve el par sin prueba en curso: queda el nombre de la clase.
        pair.LastTest = Xunit.TestContext.Current.Test?.TestDisplayName ?? Xunit.TestContext.Current.TestClass?.TestClassName;
        try
        {
            if (Interlocked.Exchange(ref _failNextCleanup, 0) == 1)
            {
                throw new InvalidOperationException("Cleanup failure requested by a test (FailNextCleanupForTests).");
            }

            await CleanAsync(pair, await SchemaAsync());
        }
#pragma warning disable CA1031 // Cualquier falla de la limpieza descarta el par; no se propaga para no tapar el resultado de la prueba.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            await DiscardQuietlyAsync(pair, heldByClass, exception.Message);
            return;
        }

        var surplus = false;
        lock (_gate)
        {
            if (heldByClass)
            {
                _heldByClasses--;
            }

            var handed = false;
            while (!handed && _waiters.Count > 0)
            {
                handed = _waiters.Dequeue().TrySetResult(pair);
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
                    _free.Push(pair);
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

    private async Task<Pair> TakeAsync(bool heldByClass, CancellationToken cancellationToken)
    {
        TaskCompletionSource<Pair?>? waiter = null;
        lock (_gate)
        {
            if (_free.Count > 0)
            {
                if (heldByClass)
                {
                    _heldByClasses++;
                }

                return _free.Pop();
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
                _waiters.Enqueue(waiter);
            }
        }

        if (waiter is not null)
        {
            Pair? handed;
            var waitLimit = WaitLimit;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(waitLimit);
            await using (limit.Token.Register(() => waiter.TrySetCanceled(limit.Token)))
            {
                try
                {
                    handed = await waiter.Task;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"No pooled pair came back in {waitLimit.TotalSeconds:0} s: {DescribeState(timedOutWaiters: 1)}. "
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
            return await CreatePairAsync(cancellationToken);
        }
        catch
        {
            ReleaseSlot(heldByClass);
            throw;
        }
    }

    // timedOutWaiters: la espera que vencio ya se cancelo, pero cuenta como una de las que esperaban.
    private string DescribeState(int timedOutWaiters)
    {
        lock (_gate)
        {
            var waiting = _waiters.Count(waiter => !waiter.Task.IsCompleted) + timedOutWaiters;
            return $"live={_live}, free={_free.Count}, waiters={waiting}, "
                + $"heldByClasses={_heldByClasses}, capacity={Capacity}";
        }
    }

    private async Task<Pair> CreatePairAsync(CancellationToken cancellationToken)
    {
        var (connectionString, factory) = await _createPair(cancellationToken);
        var pair = new Pair(connectionString, factory);
        try
        {
            // Calienta el host: arranca aca, una vez, y no en la primera peticion de la prueba que lo recibe. Server arranca el
            // host sin crear un cliente que la fabrica guarde.
            _ = factory.Server;

            var schema = await EnsureSchemaAsync(connectionString);
            pair.SeededHashes = await schema.HashSeededTablesAsync(connectionString);
        }
        catch (Exception exception)
        {
            await DisposeQuietlyAsync(pair, $"a pair that failed to start ({exception.Message})");
            throw;
        }

        Interlocked.Increment(ref _created);
        return pair;
    }

    private Task<PoolSchema> EnsureSchemaAsync(string connectionString)
    {
        lock (_gate)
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

    private Task<PoolSchema> SchemaAsync()
    {
        lock (_gate)
        {
            return _schema ?? throw new InvalidOperationException("The pool schema is built with the first pair.");
        }
    }

    private async Task CleanAsync(Pair pair, PoolSchema schema)
    {
        using var phase = TestPhaseTiming.Measure("cleanup");
        NpgsqlConnection.ClearPool(new NpgsqlConnection(pair.ConnectionString));

        await using (var connection = new NpgsqlConnection(PoolSchema.CleanupConnectionString(pair.ConnectionString)))
        {
            await connection.OpenAsync(CancellationToken.None);

            // Apaga los triggers de esta conexion: un trigger de inmutabilidad (wms.stock_movements rechaza UPDATE y DELETE)
            // hacia fallar el DELETE de cada par que tocara esa tabla, y el pool se degradaba a un host por prueba. Tambien apaga
            // las revisiones de FK, que son triggers: no hace falta, Respawn borra en el orden de las FK y vacia todo lo que no es
            // sembrado, y una fila sembrada que quedara apuntando a una borrada solo puede venir de una prueba que toco una tabla
            // sembrada, que la linea base ve (filas y contenido). Solo esta conexion: el host no la usa (sin pool).
            await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection))
            {
                await replica.ExecuteNonQueryAsync(CancellationToken.None);
            }

            await schema.Respawner.ResetAsync(connection);
            if (schema.RestoreSequencesSql.Length > 0)
            {
                await using var command = new NpgsqlCommand(schema.RestoreSequencesSql, connection);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }

        if (pair.Factory.Services.GetService<IMemoryCache>() is MemoryCache memoryCache)
        {
            memoryCache.Clear();
        }

        var accessVersion = pair.Factory.Services.GetRequiredService<ITenantAccessVersion>();
        foreach (var tenant in _fixedTenants)
        {
            await accessVersion.BumpAsync(tenant, CancellationToken.None);
        }

        if (_invalidateCaches is not null)
        {
            await _invalidateCaches(pair.Factory);
        }
    }

    // Descarta sin lanzar: lo llama un catch que ya tiene su excepcion (la de la limpieza o la de la linea base), y una falla
    // al disponer el host o borrar la base no puede taparla. Cada descarte se cuenta y se emite como fase «discard».
    private async Task DiscardQuietlyAsync(Pair pair, bool heldByClass, string reason)
    {
        var total = Interlocked.Increment(ref _discarded);
        var expected = Interlocked.Exchange(ref _expectDiscard, 0) == 1;
        var line = $"the pair returned by {pair.LastTest ?? "-"}: {reason}";
        TestHostPoolDiscards.Assembly.Record(line, expected);
        Xunit.TestContext.Current.SendDiagnosticMessage(
            $"test-host-pool: discarded {line} (discards so far: {total}{(expected ? ", requested by the test" : string.Empty)})");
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
            Xunit.TestContext.Current.SendDiagnosticMessage(
                $"test-host-pool: could not dispose {what}: {exception.GetType().Name}: {exception.Message}");
        }
    }

    // Un par menos: el cupo se libera y, si alguien espera y cabe, pasa a el (crea su par).
    private void ReleaseSlot(bool heldByClass)
    {
        lock (_gate)
        {
            _live--;
            if (heldByClass)
            {
                _heldByClasses--;
            }

            GrantSlotsLocked();
        }
    }

    // Con _gate tomado: le da un cupo a cada prueba que espera mientras quepa en Capacity (los pares de las clases no cuentan).
    private void GrantSlotsLocked()
    {
        while (_waiters.Count > 0 && _live - _heldByClasses < Capacity)
        {
            if (_waiters.Dequeue().TrySetResult(null))
            {
                _live++;
            }
        }
    }

    internal sealed class Pair(string connectionString, TFactory factory)
    {
        public string ConnectionString { get; } = connectionString;

        public TFactory Factory { get; } = factory;

        /// <summary>La prueba que devolvio el par por ultima vez: la que hay que mirar si la linea base falla.</summary>
        public string? LastTest { get; set; }

        /// <summary>El contenido de cada tabla sembrada al crear el par (<see cref="PoolSchema.HashSeededTablesAsync"/>): contar
        /// sus filas no ve una fila editada.</summary>
        public IReadOnlyDictionary<string, string> SeededHashes { get; set; } = new Dictionary<string, string>();

        public async Task VerifyBaselineAsync(PoolSchema schema)
        {
            var counts = await PoolSchema.CountRowsAsync(PoolSchema.CleanupConnectionString(ConnectionString), schema.BaselineSql);
            var unexpected = counts
                .Where(count => count.Value != schema.Baseline.GetValueOrDefault(count.Key))
                .Select(count => $"{count.Key} ({count.Value}, expected {schema.Baseline.GetValueOrDefault(count.Key)})")
                .ToList();
            var hashes = await schema.HashSeededTablesAsync(ConnectionString);
            unexpected.AddRange(hashes
                .Where(hash => hash.Value != SeededHashes.GetValueOrDefault(hash.Key))
                .Select(hash => $"{hash.Key} (seeded rows changed: same count, different content)"));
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
                await PoolSchema.DropDatabaseAsync(ConnectionString);
            }
        }
    }
}

/// <summary>
/// Los descartes de todos los pools del ensamblado, para la centinela (<see cref="TestHostPoolSentinelTests"/>). Un descarte que
/// la prueba pidio (<see cref="TestHostPool{TFactory}.FailNextCleanupForTests"/>,
/// <see cref="TestHostPool{TFactory}.ExpectDiscardForTests"/>) no cuenta; de los demas se toleran
/// <see cref="Tolerated"/> (un Docker lento, una prueba que dejo una transaccion abierta) y mas de eso falla la centinela con el
/// motivo de cada uno.
/// </summary>
internal sealed class TestHostPoolDiscards
{
    public const int Tolerated = 3;

    private readonly Lock _gate = new();
    private readonly List<string> _unexpected = [];
    private int _expected;

    public static TestHostPoolDiscards Assembly { get; } = new();

    public void Record(string reason, bool expected)
    {
        lock (_gate)
        {
            if (expected)
            {
                _expected++;
            }
            else
            {
                _unexpected.Add(reason);
            }
        }
    }

    public void Verify()
    {
        lock (_gate)
        {
            if (_unexpected.Count > Tolerated)
            {
                throw new InvalidOperationException(
                    $"The test host pool discarded {_unexpected.Count} pairs that no test asked for (tolerated: {Tolerated}; "
                    + $"requested by pool tests: {_expected}). Each discard costs a new host and database; the reasons:\n"
                    + string.Join("\n", _unexpected));
            }
        }
    }
}
