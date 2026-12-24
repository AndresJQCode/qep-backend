using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>Tarjeta 720: qué borra y qué retiene la purga del outbox de una empresa eliminada, contra el esquema migrado. El par del
/// pool no registra workers, así que el inbox de cada consumidor lo deja la prueba.</summary>
public sealed class TenantOutboxPurgeTests
{
    [Fact]
    public async Task ItDeletesBothShapesOfTheTenantAndKeepsTheRest()
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var flat = await AddOutboxAsync(lease.Factory.Services, "projects.billing-cut.ready.v1", $$"""{"tenantId":"{{tenant}}","projectName":"Portal"}""");
        var nested = await AddOutboxAsync(lease.Factory.Services, "tenancy.membership-invited.v1", $$$"""{"tenantId":{"value":"{{{tenant}}}"}}""");
        Guid[] others =
        [
            await AddOutboxAsync(lease.Factory.Services, "projects.billing-cut.ready.v1", $$"""{"tenantId":"{{other}}"}"""),
            await AddOutboxAsync(lease.Factory.Services, "wholesale.distributor-invited.v1", $$"""{"tenantId":"{{other}}","buyerTenantId":"{{tenant}}"}"""),
            await AddOutboxAsync(
                lease.Factory.Services, "geography.city_synonym.resolved.v1",
                $$"""{"operatorTenantId":"{{other}}","occurrences":[{"tenantId":"{{tenant}}"}]}"""),
        ];

        await PurgeAsync(lease.Factory.Services, tenant);

        Assert.Equal(others.Order(), (await ExistingAsync(lease.Factory.Services, [flat, nested, .. others])).Order());
    }

    [Theory]
    [InlineData("platform.audit.recorded.v1", "audit", "audit.projection")]
    [InlineData("tenancy.membership-suspended.v1", "identity", "identity.session-revocation")]
    [InlineData("tenancy.membership-removed.v1", "identity", "identity.session-revocation,identity.orphan-user-cleanup")]
    [InlineData("customers.customer.media-released.v1", "messaging", "messaging.customer-media-purge")]
    [InlineData("store.buyer-signup-requested.v1", "buyers", "buyers.signup-requested")]
    [InlineData("quotations.order.payment-proofs-detached.v1", "storage", "storage.payment-proof-detach")]
    public async Task AMessageWaitsForEveryConsumerWithAnEffectOutsideTheTenant(string eventName, string schema, string consumerList)
    {
        var consumers = consumerList.Split(',');
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        var occurredAt = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        // Una auditoría proyectada se reconoce por su entrada: va con el payload completo y la entrada sembrada.
        var payload = schema == "audit" ? AuditPayload(tenant, "r", occurredAt) : $$"""{"tenantId":"{{tenant}}"}""";
        if (schema == "audit")
        {
            await AddEntryAsync(lease.Factory.Services, tenant, "r", occurredAt);
        }

        var notClaimed = await AddOutboxAsync(lease.Factory.Services, eventName, payload);
        var processed = await AddOutboxAsync(lease.Factory.Services, eventName, payload);
        foreach (var consumer in consumers)
        {
            await AddInboxAsync(lease.Factory.Services, schema, consumer, processed, processed: true);
        }

        var waiting = new List<Guid> { notClaimed };
        // El inbox de Audit no admite un processed_at nulo: su fila sólo existe cuando ya proyectó.
        if (schema != "audit")
        {
            var claimed = await AddOutboxAsync(lease.Factory.Services, eventName, payload);
            foreach (var consumer in consumers)
            {
                await AddInboxAsync(lease.Factory.Services, schema, consumer, claimed, processed: false);
            }

            waiting.Add(claimed);
        }

        if (consumers.Length > 1)
        {
            foreach (var consumer in consumers)
            {
                var halfDone = await AddOutboxAsync(lease.Factory.Services, eventName, payload);
                await AddInboxAsync(lease.Factory.Services, schema, consumer, halfDone, processed: true);
                waiting.Add(halfDone);
            }
        }

        await PurgeAsync(lease.Factory.Services, tenant);

        Assert.Equal(waiting.Order(), (await ExistingAsync(lease.Factory.Services, [processed, .. waiting])).Order());
    }

    // Una auditoría que la proyección apartó tiene processed_at y no tiene su entrada en audit.entries: el outbox es su única copia.
    // También las apartadas antes del despliegue de la purga, o por un pod viejo: no dependen de ninguna marca.
    [Theory]
    [InlineData("without occurredAt")]
    [InlineData("occurredAt is not a date")]
    [InlineData("resourceId is too long")]
    public async Task ASetAsideAuditIsKeptAndDoesNotHoldThePurgeOpen(string unreadable)
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var services = lease.Factory.Services;
        var tenant = Guid.CreateVersion7();
        var occurredAt = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var payload = unreadable switch
        {
            "without occurredAt" => $$"""{"tenantId":"{{tenant}}","actorId":"{{Actor}}","action":"a","resourceType":"t","resourceId":"r"}""",
            "occurredAt is not a date" => $$"""{"tenantId":"{{tenant}}","actorId":"{{Actor}}","action":"a","resourceType":"t","resourceId":"r","occurredAt":"ayer"}""",
            _ => AuditPayload(tenant, new string('r', 151), occurredAt),
        };
        var setAside = await AddOutboxAsync(services, "platform.audit.recorded.v1", payload);
        await AddInboxAsync(services, "audit", "audit.projection", setAside, processed: true);
        var projected = await AddOutboxAsync(services, "platform.audit.recorded.v1", AuditPayload(tenant, "projected", occurredAt));
        await AddInboxAsync(services, "audit", "audit.projection", projected, processed: true);
        await AddEntryAsync(services, tenant, "projected", occurredAt);

        await PurgeAsync(services, tenant);

        Assert.Equal([setAside], await ExistingAsync(services, [setAside, projected]));
        Assert.Equal(0, await PurgeAsync(services, tenant));
    }

    // El payload trae hasta 100 ns y la columna guarda microsegundos: el cruce no puede pedir la fecha exacta. Corre con su propio host
    // para que la proyecte el AuditProjectionWorker real.
    [Fact]
    public async Task AnAuditProjectedByTheRealWorkerIsDeleted()
    {
        await using var database = await TenancyTestDatabase.StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = factory.CreateClient();
        var tenant = Guid.CreateVersion7();
        var occurredAt = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);
        var id = await AddOutboxAsync(factory.Services, "platform.audit.recorded.v1", AuditPayload(tenant, "real", occurredAt));
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (await EntryCountAsync(factory.Services, tenant) == 0)
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(60), "The audit projection worker did not project the message.");
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        }

        await PurgeAsync(factory.Services, tenant);

        Assert.Empty(await ExistingAsync(factory.Services, [id]));
    }

    [Fact]
    public async Task APendingMessageOfAnotherConsumerIsDeleted()
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        var pending = await AddOutboxAsync(lease.Factory.Services, "projects.milestone.due.v1", $$"""{"tenantId":"{{tenant}}"}""");

        await PurgeAsync(lease.Factory.Services, tenant);

        Assert.Empty(await ExistingAsync(lease.Factory.Services, [pending]));
    }

    [Fact]
    public async Task ItReturnsHowManyRowsItFound()
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        await AddOutboxAsync(lease.Factory.Services, "projects.billing-cut.ready.v1", $$"""{"tenantId":"{{tenant}}"}""");
        await AddOutboxAsync(lease.Factory.Services, "platform.audit.recorded.v1", $$"""{"tenantId":"{{tenant}}"}""");

        // Encontró las dos aunque retenga la auditoría sin proyectar; después sólo queda esa.
        Assert.Equal(2, await PurgeAsync(lease.Factory.Services, tenant));
        Assert.Equal(1, await PurgeAsync(lease.Factory.Services, tenant));
        Assert.Equal(0, await PurgeAsync(lease.Factory.Services, Guid.CreateVersion7()));
    }

    // La lectura recorre todo el outbox: con el timeout por defecto, en una tabla grande la purga fallaría siempre.
    [Fact]
    public async Task ItsCommandsRunWithTheirOwnTimeoutAndTheContextKeepsItsOwn()
    {
        var timeouts = new OutboxCommandTimeouts();
        await using var database = await TenancyTestDatabase.StartDatabaseAsync();
        using var factory = new QepApiFactory(
            database.GetConnectionString(),
            testServices: services => services.ConfigureDbContext<TenancyDbContext>(options => options.AddInterceptors(timeouts)));
        using var client = factory.CreateClient();
        var tenant = Guid.CreateVersion7();
        await AddOutboxAsync(factory.Services, "projects.milestone.due.v1", $$"""{"tenantId":"{{tenant}}"}""");
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        context.Database.SetCommandTimeout(17);
        timeouts.Seen.Clear();

        await scope.ServiceProvider.GetRequiredService<ITenantOutboxPurge>().PurgeAsync(tenant, TestContext.Current.CancellationToken);

        // La lectura y el borrado.
        Assert.Equal([300, 300], timeouts.Seen);
        Assert.Equal(17, context.Database.GetCommandTimeout());
    }

    private sealed class OutboxCommandTimeouts : DbCommandInterceptor
    {
        public ConcurrentQueue<int> Seen { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command)
        {
            if (command.CommandText.Contains("platform.outbox_messages AS outbox", StringComparison.Ordinal))
            {
                Seen.Enqueue(command.CommandTimeout);
            }
        }
    }

    // Más de un lote de borrado (1000): no queda resto.
    [Fact]
    public async Task ItDeletesMoreRowsThanOneBatch()
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        await using (var scope = lease.Factory.Services.CreateAsyncScope())
        {
            var payload = $$"""{"tenantId":"{{tenant}}"}""";
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
                SELECT gen_random_uuid(), 'projects.milestone.due.v1', {payload}::jsonb, 'test', now(), 0 FROM generate_series(1, 2500)
                """,
                TestContext.Current.CancellationToken);
        }

        Assert.Equal(2500, await PurgeAsync(lease.Factory.Services, tenant));
        Assert.Equal(0, await PurgeAsync(lease.Factory.Services, tenant));
    }

    private static async Task<int> PurgeAsync(IServiceProvider services, Guid tenantId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITenantOutboxPurge>()
            .PurgeAsync(tenantId, TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> AddOutboxAsync(IServiceProvider services, string eventName, string payload)
    {
        var id = Guid.CreateVersion7();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({id}, {eventName}, {payload}::jsonb, 'test', now(), 0)
            """,
            TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>La fila del inbox de <paramref name="consumer"/>; sin <paramref name="processed"/>, reclamada y sin terminar.</summary>
    private static async Task AddInboxAsync(IServiceProvider services, string schema, string consumer, Guid messageId, bool processed)
    {
        await using var scope = services.CreateAsyncScope();
        // El esquema sale de los casos de arriba; Audit no tiene columna de intentos.
        var sql = schema == "audit"
            ? "INSERT INTO audit.inbox_messages (consumer, message_id, processed_at) VALUES ({0}, {1}, CASE WHEN {2} THEN now() END)"
            : $"INSERT INTO {schema}.inbox_messages (consumer, message_id, processed_at, attempts) VALUES ({{0}}, {{1}}, CASE WHEN {{2}} THEN now() END, 1)";
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlRawAsync(
            sql, [consumer, messageId, processed], TestContext.Current.CancellationToken);
    }

    private static readonly Guid Actor = Guid.Parse("01900000-0000-7000-8000-00000000ac01");

    private static string AuditPayload(Guid tenantId, string resourceId, DateTimeOffset occurredAt) =>
        $$"""{"tenantId":"{{tenantId}}","actorId":"{{Actor}}","action":"a","resourceType":"t","resourceId":"{{resourceId}}","occurredAt":"{{occurredAt:O}}"}""";

    /// <summary>La entrada que la proyección deja de un <see cref="AuditPayload"/>.</summary>
    private static async Task AddEntryAsync(IServiceProvider services, Guid tenantId, string resourceId, DateTimeOffset occurredAt)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"""
            INSERT INTO audit.entries (id, tenant_id, actor_id, actor_type, action, resource_type, resource_id, outcome, changed_fields, source, occurred_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {Actor}, 'System', 'a', 't', {resourceId}, '', '[]'::jsonb, '', {occurredAt})
            """,
            TestContext.Current.CancellationToken);
    }

    private static async Task<long> EntryCountAsync(IServiceProvider services, Guid tenantId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM audit.entries WHERE tenant_id = {tenantId}")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<List<Guid>> ExistingAsync(IServiceProvider services, Guid[] ids)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM platform.outbox_messages WHERE id = ANY({ids})")
            .ToListAsync(TestContext.Current.CancellationToken);
    }
}
