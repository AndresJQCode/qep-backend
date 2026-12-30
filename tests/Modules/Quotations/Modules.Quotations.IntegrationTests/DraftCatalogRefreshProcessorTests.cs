using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Messaging;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 903 §3.2: la toma y la actualización de cada fila de la cola. El catálogo se cambia por SQL, que no publica, y la fila se
/// encola o se publica a mano. Base propia: se le ponen disparadores y la cola se lee entera.
/// </summary>
public sealed class DraftCatalogRefreshProcessorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACatalogMessageRefreshesTheDraft()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var draft = await DraftAsync(fx);
        await ChangePriceAsync(fx, 238_000m);
        await PublishAsync(fx, [fx.VariantId], DateTimeOffset.UtcNow);

        await ExpandAsync(factory);

        Assert.Equal(1, await QueuedAsync(fx));
        await RefreshAsync(factory);

        var saved = await GetAsync(fx, draft.Id);
        Assert.Equal((238_000m, draft.Version + 1), (saved.Total, saved.Version));
        Assert.Equal(0, await QueuedAsync(fx));
    }

    // Spec 917 (CA-1a y CA-2): una sola pasada de cada procesador. Los 45 mensajes viejos de otro tenant no le quitan el lugar.
    [Fact]
    public async Task ABusyTenantDoesNotDelayTheChangeOfAnother()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var busy = await SetUpAsync(factory);
        var quiet = await SetUpAsync(factory);
        var draft = await DraftAsync(quiet);
        await DrainAsync(factory);
        await ChangePriceAsync(quiet, 238_000m);
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 45; index++)
        {
            await PublishAsync(busy, [Guid.CreateVersion7()], now.AddMinutes(-10).AddSeconds(index));
        }

        await PublishAsync(quiet, [quiet.VariantId], now);

        await factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>().ProcessBatchAsync(Ct);
        await factory.Services.GetRequiredService<DraftCatalogRefreshProcessor>().ProcessBatchAsync(Ct);

        Assert.Equal(238_000m, (await GetAsync(quiet, draft.Id)).Total);
    }

    // Spec 917 (CA-2): las 60 filas apuntan a cotizaciones que no existen; salen de la cola al tomarlas, 10 por lote.
    [Fact]
    public async Task ABusyQueueDoesNotDelayTheDraftOfAnotherTenant()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var busy = await SetUpAsync(factory);
        var quiet = await SetUpAsync(factory);
        var draft = await DraftAsync(quiet);
        await DrainAsync(factory);
        await ChangePriceAsync(quiet, 238_000m);
        await SqlAsync(
            busy,
            "INSERT INTO quotations.draft_catalog_refreshes (quotation_id, tenant_id, requested_at, next_attempt_at, attempts) " +
            $"SELECT gen_random_uuid(), '{busy.TenantId}', at, at, 0 " +
            "FROM (SELECT now() - interval '1 hour' + n * interval '1 second' AS at FROM generate_series(1, 60) AS n) AS due",
            expected: 60);
        await EnqueueAsync(quiet);

        await factory.Services.GetRequiredService<DraftCatalogRefreshProcessor>().ProcessBatchAsync(Ct);

        Assert.Equal(238_000m, (await GetAsync(quiet, draft.Id)).Total);
        Assert.Equal(50, await QueuedAsync(busy));
    }

    // Spec 917 (CA-1b): un cambio de todo el tenant cubre los mensajes suyos que ya estaban visibles.
    [Fact]
    public async Task AWholeCatalogMessageFinishesTheOnesItCovers()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var first = await DraftAsync(fx);
        var second = await DraftAsync(fx);
        await DrainAsync(factory);
        await ChangePriceAsync(fx, 238_000m);
        var ids = await PublishWholeCatalogAndLaterAsync(fx, later: 30);

        await factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>().ProcessBatchAsync(Ct);

        Assert.Equal(31, await FinishedAsync(fx, ids));
        await RefreshAsync(factory);
        foreach (var draft in new[] { first, second })
        {
            var saved = await GetAsync(fx, draft.Id);
            Assert.Equal((238_000m, draft.Version + 1), (saved.Total, saved.Version));
        }
    }

    [Fact]
    public async Task AMessageClaimedByAnotherReplicaIsNotFinished()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        await DraftAsync(fx);
        await DrainAsync(factory);
        var ids = await PublishWholeCatalogAndLaterAsync(fx, later: 25);
        var claimed = ids[^1];
        await SqlAsync(
            fx,
            "INSERT INTO quotations.inbox_messages (consumer, message_id, claimed_until, attempts) " +
            $"VALUES ('quotations.catalog-events', '{claimed}', now() + interval '10 minutes', 1)");

        await factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>().ProcessBatchAsync(Ct);

        Assert.Equal(25, await FinishedAsync(fx, ids));
        await SqlAsync(
            fx,
            "UPDATE quotations.inbox_messages SET attempts = attempts " +
            $"WHERE message_id = '{claimed}' AND processed_at IS NULL AND attempts = 1");
    }

    // La lista de cubiertos se lee antes de encolar: un cambio que llega mientras se encola no está en ella, y no se pierde.
    [Fact]
    public async Task AChangeArrivingWhileEnqueuingIsNotFinished()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        await DraftAsync(fx);
        await DrainAsync(factory);
        var first = await PublishAsync(fx, null, DateTimeOffset.UtcNow);
        var late = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            "CREATE FUNCTION quotations.publish_late() RETURNS trigger LANGUAGE plpgsql AS $body$ BEGIN " +
            "INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts) " +
            $"VALUES ('{late}', 'catalog.pricing.changed.v1', " +
            $"jsonb_build_object('tenantId', '{fx.TenantId}', 'variantIds', null), '{fx.TenantId}', now(), 0); " +
            "RETURN NULL; END $body$");
        await ExecuteSqlAsync(
            factory,
            "CREATE TRIGGER publish_late AFTER INSERT ON quotations.draft_catalog_refreshes FOR EACH STATEMENT " +
            "EXECUTE FUNCTION quotations.publish_late()");

        await factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>().ProcessBatchAsync(Ct);

        Assert.Equal(1, await FinishedAsync(fx, [first]));
        await SqlAsync(fx, $"UPDATE platform.outbox_messages SET attempts = attempts WHERE id = '{late}'");
        Assert.Equal(0, await FinishedAsync(fx, [late]));
    }

    [Fact]
    public async Task AFailedExpansionFinishesNothing()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var draft = await DraftAsync(fx);
        await DrainAsync(factory);
        await ChangePriceAsync(fx, 238_000m);
        var ids = await PublishWholeCatalogAndLaterAsync(fx, later: 3);
        await ExecuteSqlAsync(
            factory,
            "CREATE FUNCTION quotations.break_enqueue() RETURNS trigger LANGUAGE plpgsql AS " +
            "$body$ BEGIN RAISE EXCEPTION 'broken enqueue'; END $body$");
        await ExecuteSqlAsync(
            factory,
            "CREATE TRIGGER break_enqueue BEFORE INSERT ON quotations.draft_catalog_refreshes FOR EACH ROW " +
            "EXECUTE FUNCTION quotations.break_enqueue()");
        var events = factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>();

        await events.ProcessBatchAsync(Ct);

        Assert.Equal(0, await FinishedAsync(fx, ids));
        await SqlAsync(fx, "DROP TRIGGER break_enqueue ON quotations.draft_catalog_refreshes", expected: -1);
        await SqlAsync(
            fx,
            "UPDATE quotations.inbox_messages SET claimed_until = now() - interval '1 second' " +
            "WHERE consumer = 'quotations.catalog-events' AND processed_at IS NULL",
            expected: 4);
        await DrainAsync(factory);
        Assert.Equal(4, await FinishedAsync(fx, ids));
        Assert.Equal(238_000m, (await GetAsync(fx, draft.Id)).Total);
    }

    [Fact]
    public async Task OneFailingDraftDoesNotStopTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var broken = await DraftAsync(fx);
        var healthy = await DraftAsync(fx);
        await ChangePriceAsync(fx, 238_000m);
        await EnqueueAsync(fx);
        await BreakAsync(fx, broken.Id);

        await RefreshAsync(factory);

        Assert.Equal(238_000m, (await GetAsync(fx, healthy.Id)).Total);
        var untouched = await GetAsync(fx, broken.Id);
        Assert.Equal((119_000m, broken.Version), (untouched.Total, untouched.Version));
        Assert.Equal(1, await QueuedAsync(fx));
    }

    [Fact]
    public async Task AFailedDraftIsRetriedLater()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var draft = await DraftAsync(fx);
        await ChangePriceAsync(fx, 238_000m);
        await EnqueueAsync(fx);
        await BreakAsync(fx, draft.Id);
        await RefreshAsync(factory);

        // Aplazada: un intento contado y todavía no vence.
        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                factory,
                "UPDATE quotations.draft_catalog_refreshes SET next_attempt_at = now() - interval '1 second' " +
                "WHERE attempts = 1 AND next_attempt_at > now()"));
        await SqlAsync(fx, "DROP TRIGGER break_draft ON quotations.quotations", expected: -1);
        await RefreshAsync(factory);

        Assert.Equal(238_000m, (await GetAsync(fx, draft.Id)).Total);
        Assert.Equal(0, await QueuedAsync(fx));
    }

    // 9.000.000 a 100.000 cabe; a 119.000 no: reintentar daría lo mismo.
    [Fact]
    public async Task ADraftThatDoesNotFitLeavesTheQueueUnchanged()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory, price: 100_000m);
        var draft = await DraftAsync(fx, quantity: 9_000_000m);
        await ChangePriceAsync(fx, 119_000m);
        await EnqueueAsync(fx);

        await RefreshAsync(factory);

        var saved = await GetAsync(fx, draft.Id);
        Assert.Equal((900_000_000_000m, draft.Version), (saved.Total, saved.Version));
        Assert.Equal(0, await QueuedAsync(fx));
    }

    // El log de «no cabe» sale entre el rollback y el descarte: ahí llega la corrección del catálogo.
    [Fact]
    public async Task AChangeArrivingBetweenTheFailureAndTheDiscardStaysInTheQueue()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory, price: 100_000m);
        var draft = await DraftAsync(fx, quantity: 9_000_000m);
        await ChangePriceAsync(fx, 119_000m);
        await EnqueueAsync(fx);
        var fix = new OnError<DraftCatalogRefreshProcessor>(async () =>
        {
            await ChangePriceAsync(fx, 50_000m);
            await EnqueueAsync(fx);
        });
        var processor = new DraftCatalogRefreshProcessor(factory.Services.GetRequiredService<IServiceScopeFactory>(), fix);

        await processor.ProcessBatchAsync(Ct);

        Assert.Equal(1, await QueuedAsync(fx));
        await RefreshAsync(factory);
        var saved = await GetAsync(fx, draft.Id);
        Assert.Equal((450_000_000_000m, draft.Version + 1), (saved.Total, saved.Version));
    }

    [Fact]
    public async Task ATenantBeingDeletedIsDiscarded()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var draft = await DraftAsync(fx);
        await ChangePriceAsync(fx, 238_000m);
        await EnqueueAsync(fx);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, fx.TenantId);

        await RefreshAsync(factory);

        Assert.Equal(0, await QueuedAsync(fx));
        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                factory, $"UPDATE quotations.quotations SET version = version WHERE id = '{draft.Id}' AND version = {draft.Version}"));
    }

    // Spec 917 (CA-3): el borrador roto va primero en el lote; que falle mover su fila no deja sin hacer al sano.
    [Fact]
    public async Task AFailedRescheduleDoesNotStopTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var broken = await DraftAsync(fx);
        var healthy = await DraftAsync(fx);
        await ChangePriceAsync(fx, 238_000m);
        await EnqueueAsync(fx);
        await PutFirstAsync(fx, broken.Id);
        await BreakAsync(fx, broken.Id);
        await BreakQueueAsync(fx, "UPDATE", broken.Id);
        var logger = new RecordingLogger<DraftCatalogRefreshProcessor>();

        var taken = await ProcessorWith(factory, logger).ProcessBatchAsync(Ct);

        Assert.True(taken);
        Assert.Equal(238_000m, (await GetAsync(fx, healthy.Id)).Total);
        // El primer intento es un aviso: el único error es el de la fila que no se pudo reagendar.
        Assert.Equal((object)broken.Id, Assert.Single(Errors(logger)).State["QuotationId"]);
        await FixQueueAsync(fx);
        await SqlAsync(
            fx,
            "UPDATE quotations.draft_catalog_refreshes SET attempts = attempts " +
            $"WHERE quotation_id = '{broken.Id}' AND attempts = 0");
    }

    [Fact]
    public async Task AFailedDiscardDoesNotStopTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory, price: 100_000m);
        var broken = await DraftAsync(fx, quantity: 9_000_000m);
        var healthy = await DraftAsync(fx);
        await ChangePriceAsync(fx, 119_000m);
        await EnqueueAsync(fx);
        await PutFirstAsync(fx, broken.Id);
        var fail = new OnError<DraftCatalogRefreshProcessor>(() => BreakQueueAsync(fx, "DELETE", broken.Id));

        var taken = await ProcessorWith(factory, fail).ProcessBatchAsync(Ct);

        Assert.True(taken);
        Assert.Equal(119_000m, (await GetAsync(fx, healthy.Id)).Total);
        // Dos errores del roto: que no cabe, y que su fila no se pudo descartar.
        Assert.Equal([broken.Id, broken.Id], Errors(fail.Recorded).Select(entry => (Guid)entry.State["QuotationId"]!));
        await FixQueueAsync(fx);
        Assert.Equal(1, await QueuedAsync(fx));
    }

    // Sin fila movida no hay nada que repetir enseguida: el worker espera el timbre o la red de seguridad.
    [Fact]
    public async Task ABatchThatMovedNothingDoesNotAskForAnother()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var fx = await SetUpAsync(factory);
        var broken = await DraftAsync(fx);
        await ChangePriceAsync(fx, 238_000m);
        await EnqueueAsync(fx);
        await BreakAsync(fx, broken.Id);
        await BreakQueueAsync(fx, "UPDATE", broken.Id);
        var logger = new RecordingLogger<DraftCatalogRefreshProcessor>();

        var taken = await ProcessorWith(factory, logger).ProcessBatchAsync(Ct);

        Assert.False(taken);
        Assert.Equal((object)broken.Id, Assert.Single(Errors(logger)).State["QuotationId"]);
    }

    private static DraftCatalogRefreshProcessor ProcessorWith(
        QepApiFactory factory, ILogger<DraftCatalogRefreshProcessor> logger) =>
        new(factory.Services.GetRequiredService<IServiceScopeFactory>(), logger);

    private static IEnumerable<RecordedLogEntry> Errors(RecordingLogger<DraftCatalogRefreshProcessor> logger) =>
        logger.Entries.Where(entry => entry.Level == LogLevel.Error);

    // Corre la acción una vez, en el primer log de error.
    private sealed class OnError<T>(Func<Task> action) : ILogger<T>
    {
        private Func<Task>? _pending = action;

        public RecordingLogger<T> Recorded { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Recorded.Log(logLevel, eventId, state, exception, formatter);
            if (logLevel == LogLevel.Error)
            {
                Interlocked.Exchange(ref _pending, null)?.Invoke().GetAwaiter().GetResult();
            }
        }
    }

    private sealed record Fixture(QepApiFactory Factory, HttpClient Client, Guid TenantId, Guid CustomerId, Guid VariantId);

    private static async Task<Fixture> SetUpAsync(QepApiFactory factory, decimal price = 119_000m)
    {
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var variantId = await CreateProductWithScalesAsync(client, tenantId, baseCop: price, scales: NoDiscountScales());
        return new Fixture(factory, client, tenantId, customerId, variantId);
    }

    private static async Task<QuotationResponse> DraftAsync(Fixture fx, decimal quantity = 1m)
    {
        var quotation = await CreateQuotationAsync(fx.Client, fx.TenantId, fx.CustomerId);
        using var response = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{quotation.Id}/items", new AddQuotationItemRequest(fx.VariantId, quantity), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await GetAsync(fx, quotation.Id);
    }

    private static async Task<QuotationResponse> GetAsync(Fixture fx, Guid quotationId)
    {
        var quotation = await fx.Client.GetFromJsonAsync<QuotationResponse>(
            $"{QuotationsUrl(fx.TenantId)}/{quotationId}", Ct);
        Assert.NotNull(quotation);
        return quotation;
    }

    private static async Task SqlAsync(Fixture fx, string sql, int expected = 1) =>
        Assert.Equal(expected, await ExecuteSqlAsync(fx.Factory, sql));

    private static Task ChangePriceAsync(Fixture fx, decimal price) => SqlAsync(
        fx,
        $"UPDATE catalog.product_prices SET amount = {price.ToString(CultureInfo.InvariantCulture)} " +
        $"WHERE variant_id = '{fx.VariantId}' AND currency = 'COP'");

    // Un guardado de ese borrador falla en la base, como cualquier error que no es del dominio.
    private static async Task BreakAsync(Fixture fx, Guid quotationId)
    {
        await ExecuteSqlAsync(
            fx.Factory,
            "CREATE FUNCTION quotations.break_draft() RETURNS trigger LANGUAGE plpgsql AS " +
            "$body$ BEGIN RAISE EXCEPTION 'broken draft'; END $body$");
        await ExecuteSqlAsync(
            fx.Factory,
            "CREATE TRIGGER break_draft BEFORE UPDATE ON quotations.quotations FOR EACH ROW " +
            $"WHEN (OLD.id = '{quotationId}') EXECUTE FUNCTION quotations.break_draft()");
    }

    private static Task PutFirstAsync(Fixture fx, Guid quotationId) => SqlAsync(
        fx,
        "UPDATE quotations.draft_catalog_refreshes SET next_attempt_at = next_attempt_at - interval '1 minute' " +
        $"WHERE quotation_id = '{quotationId}'");

    // La base rechaza esa operación sobre la fila de la cola de ese borrador.
    private static async Task BreakQueueAsync(Fixture fx, string operation, Guid quotationId)
    {
        await ExecuteSqlAsync(
            fx.Factory,
            "CREATE FUNCTION quotations.break_queue() RETURNS trigger LANGUAGE plpgsql AS " +
            "$body$ BEGIN RAISE EXCEPTION 'broken queue'; END $body$");
        await ExecuteSqlAsync(
            fx.Factory,
            $"CREATE TRIGGER break_queue BEFORE {operation} ON quotations.draft_catalog_refreshes FOR EACH ROW " +
            $"WHEN (OLD.quotation_id = '{quotationId}') EXECUTE FUNCTION quotations.break_queue()");
    }

    private static Task FixQueueAsync(Fixture fx) =>
        SqlAsync(fx, "DROP TRIGGER break_queue ON quotations.draft_catalog_refreshes", expected: -1);

    private static async Task EnqueueAsync(Fixture fx)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDraftCatalogRefreshQueue>()
            .EnqueueAsync(fx.TenantId, [fx.VariantId], DateTimeOffset.UtcNow.AddSeconds(-1), Ct);
    }

    // El aviso como lo deja Catalog: el tenant en correlation_id, y variantIds en null si es de toda la empresa.
    private static async Task<Guid> PublishAsync(Fixture fx, IReadOnlyList<Guid>? variantIds, DateTimeOffset occurredAt)
    {
        var id = Guid.CreateVersion7();
        var variants = variantIds is null
            ? "null"
            : $"jsonb_build_array({string.Join(", ", variantIds.Select(variant => $"'{variant}'"))})";
        await SqlAsync(
            fx,
            "INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts) " +
            $"VALUES ('{id}', 'catalog.pricing.changed.v1', " +
            $"jsonb_build_object('tenantId', '{fx.TenantId}', 'variantIds', {variants}), " +
            $"'{fx.TenantId}', '{occurredAt.ToString("O", CultureInfo.InvariantCulture)}', 0)");
        return id;
    }

    // Uno de todo el tenant y, después, otros del mismo tenant: de variantes y de todo, alternados.
    private static async Task<Guid[]> PublishWholeCatalogAndLaterAsync(Fixture fx, int later)
    {
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);
        List<Guid> ids = [await PublishAsync(fx, null, start)];
        for (var index = 1; index <= later; index++)
        {
            ids.Add(await PublishAsync(fx, index % 2 == 0 ? null : [fx.VariantId], start.AddSeconds(index)));
        }

        return [.. ids];
    }

    // La sentencia no cambia nada: cuenta los de esa lista que el consumidor del catálogo ya terminó.
    private static Task<int> FinishedAsync(Fixture fx, IReadOnlyList<Guid> ids) =>
        ExecuteSqlAsync(
            fx.Factory,
            "UPDATE quotations.inbox_messages SET attempts = attempts " +
            "WHERE consumer = 'quotations.catalog-events' AND processed_at IS NOT NULL " +
            $"AND message_id IN ({string.Join(", ", ids.Select(id => $"'{id}'"))})");

    private static async Task ExpandAsync(QepApiFactory factory)
    {
        var events = factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>();
        while (await events.ProcessBatchAsync(Ct))
        {
        }
    }

    // Lo que dejó publicado la preparación, hasta el borrador.
    private static async Task DrainAsync(QepApiFactory factory)
    {
        await ExpandAsync(factory);
        await RefreshAsync(factory);
    }

    private static async Task RefreshAsync(QepApiFactory factory)
    {
        var processor = factory.Services.GetRequiredService<DraftCatalogRefreshProcessor>();
        while (await processor.ProcessBatchAsync(Ct))
        {
        }
    }

    // La sentencia no cambia nada: cuenta las filas de la cola del tenant.
    private static Task<int> QueuedAsync(Fixture fx) =>
        ExecuteSqlAsync(
            fx.Factory,
            $"UPDATE quotations.draft_catalog_refreshes SET attempts = attempts WHERE tenant_id = '{fx.TenantId}'");
}
