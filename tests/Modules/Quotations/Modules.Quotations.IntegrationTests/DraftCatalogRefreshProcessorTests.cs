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
        await SqlAsync(
            fx,
            "INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts) " +
            $"VALUES ('{Guid.CreateVersion7()}', 'catalog.pricing.changed.v1', " +
            $"jsonb_build_object('tenantId', '{fx.TenantId}', 'variantIds', jsonb_build_array('{fx.VariantId}')), " +
            $"'{fx.TenantId}', now(), 0)");

        var events = factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>();
        while (await events.ProcessBatchAsync(Ct))
        {
        }

        Assert.Equal(1, await QueuedAsync(fx));
        await RefreshAsync(factory);

        var saved = await GetAsync(fx, draft.Id);
        Assert.Equal((238_000m, draft.Version + 1), (saved.Total, saved.Version));
        Assert.Equal(0, await QueuedAsync(fx));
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

        var taken = await factory.Services.GetRequiredService<DraftCatalogRefreshProcessor>().ProcessBatchAsync(Ct);

        Assert.True(taken);
        Assert.Equal(238_000m, (await GetAsync(fx, healthy.Id)).Total);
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
        var processor = new DraftCatalogRefreshProcessor(factory.Services.GetRequiredService<IServiceScopeFactory>(), fail);

        await processor.ProcessBatchAsync(Ct);

        Assert.Equal(119_000m, (await GetAsync(fx, healthy.Id)).Total);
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

        var taken = await factory.Services.GetRequiredService<DraftCatalogRefreshProcessor>().ProcessBatchAsync(Ct);

        Assert.False(taken);
    }

    // Corre la acción una vez, en el primer log de error.
    private sealed class OnError<T>(Func<Task> action) : ILogger<T>
    {
        private Func<Task>? _pending = action;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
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
