using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Messaging.Infrastructure.Coexistence;
using Modules.Tenancy.Application;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-29: Messaging consume el evento de conexión por coexistencia y deja la importación del historial en
/// <c>Pending</c>, con la hora de conexión del evento.</summary>
public sealed class CoexistenceEventsTests
{
    private const string ConnectedEvent = "integrations.whatsapp-coexistence-connected.v1";

    [Fact]
    public async Task TheEventCreatesAPendingSyncWithTheConnectionTime()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var connectedAt = new DateTimeOffset(2026, 10, 29, 15, 30, 0, TimeSpan.Zero);
        await InsertEventAsync(connectionString, tenantId, connectionId, connectedAt);

        await DrainCoexistenceEventsAsync(factory);

        Assert.Equal(
            $"{tenantId}|Pending|Pending",
            await ScalarAsync<string>(
                connectionString,
                "SELECT tenant_id || '|' || contacts_state || '|' || history_state FROM messaging.history_syncs WHERE connection_id = @id",
                ("id", connectionId)));
        Assert.Equal(
            connectedAt.UtcDateTime,
            await ScalarAsync<DateTime>(connectionString, "SELECT connected_at AT TIME ZONE 'UTC' FROM messaging.history_syncs WHERE connection_id = @id", ("id", connectionId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events' AND processed_at IS NOT NULL"));
    }

    [Fact]
    public async Task ProcessingTheSameEventTwiceKeepsOneRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var connectedAt = new DateTimeOffset(2026, 10, 29, 15, 30, 0, TimeSpan.Zero);
        await InsertEventAsync(connectionString, tenantId, connectionId, connectedAt);
        await DrainCoexistenceEventsAsync(factory);

        // Un evento repetido llega con otra hora: la fila ya creada no se toca.
        await ExecuteAsync(connectionString, "DELETE FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events'");
        await ExecuteAsync(
            connectionString,
            "UPDATE platform.outbox_messages SET payload = jsonb_set(payload, '{occurredAt}', to_jsonb(@later::text)) WHERE event_name = @eventName",
            ("later", connectedAt.AddHours(5).ToString("O")), ("eventName", ConnectedEvent));
        await DrainCoexistenceEventsAsync(factory);

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.history_syncs"));
        Assert.Equal(
            connectedAt.UtcDateTime,
            await ScalarAsync<DateTime>(connectionString, "SELECT connected_at AT TIME ZONE 'UTC' FROM messaging.history_syncs WHERE connection_id = @id", ("id", connectionId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events' AND processed_at IS NOT NULL"));
    }

    [Fact]
    public async Task TwoDistinctMessagesForTheSameConnectionKeepOneRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var connectedAt = new DateTimeOffset(2026, 10, 29, 15, 30, 0, TimeSpan.Zero);
        await InsertEventAsync(connectionString, tenantId, connectionId, connectedAt);
        await InsertEventAsync(connectionString, tenantId, connectionId, connectedAt.AddHours(2));

        await DrainCoexistenceEventsAsync(factory);

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.history_syncs"));
        Assert.Equal(2L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events' AND processed_at IS NOT NULL"));
    }

    [Theory]
    [InlineData("""{"tenantId":"not-a-guid","connectionId":null}""")]
    [InlineData("""{"tenantId":"6f1c2f0e-7d6b-4c1a-9a53-0d8f3c2b1a11","connectionId":"0b4b7a8e-1d52-4a0e-8d55-3f6d8f1c9a22"}""")]
    [InlineData("""{"tenantId":"6f1c2f0e-7d6b-4c1a-9a53-0d8f3c2b1a11","connectionId":"0b4b7a8e-1d52-4a0e-8d55-3f6d8f1c9a22","occurredAt":"ayer"}""")]
    public async Task AMalformedPayloadIsMarkedProcessedWithoutARow(string payload)
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        await InsertRawEventAsync(connectionString, payload);

        await DrainCoexistenceEventsAsync(factory);

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.history_syncs"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events' AND processed_at IS NOT NULL"));
    }

    /// <summary>Dos réplicas leen el mismo mensaje y sólo una gana el reclamo del inbox.</summary>
    [Fact]
    public async Task TwoReplicasApplyAnEventOnce()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var connectionId = Guid.NewGuid();
        await InsertEventAsync(connectionString, Guid.NewGuid(), connectionId, new DateTimeOffset(2026, 10, 29, 15, 30, 0, TimeSpan.Zero));
        var scopes = factory.Services.GetRequiredService<IServiceScopeFactory>();
        var first = new CoexistenceEventsProcessor(scopes, NullLogger<CoexistenceEventsProcessor>.Instance);
        var second = new CoexistenceEventsProcessor(scopes, NullLogger<CoexistenceEventsProcessor>.Instance);
        var cancellationToken = TestContext.Current.CancellationToken;

        await Task.WhenAll(first.ProcessBatchAsync(cancellationToken), second.ProcessBatchAsync(cancellationToken));

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.history_syncs WHERE connection_id = @id", ("id", connectionId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events' AND processed_at IS NOT NULL"));
        Assert.Equal(1, await ScalarAsync<int>(connectionString, "SELECT attempts FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events'"));
    }

    [Fact]
    public async Task TheClaimLastsTheFixedLeaseWhileTheEventIsApplied()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        DateTimeOffset? claimedUntil = null;
        using var host = WithDeletionStateHook(factory, async () => claimedUntil = await ClaimedUntilAsync(connectionString));
        await InsertEventAsync(connectionString, Guid.NewGuid(), Guid.NewGuid(), new DateTimeOffset(2026, 10, 29, 15, 30, 0, TimeSpan.Zero));
        var startedAt = DateTimeOffset.UtcNow;

        await host.Services.GetRequiredService<CoexistenceEventsProcessor>().ProcessBatchAsync(TestContext.Current.CancellationToken);

        Assert.True(claimedUntil >= startedAt + TimeSpan.FromMinutes(2) - TimeSpan.FromSeconds(1), $"claimed_until = {claimedUntil:O}");
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.history_syncs"));
    }

    // El reclamo venció a mitad y otra réplica ya terminó el mensaje: la marca condicional lanza y el alta se deshace.
    [Fact]
    public async Task AnEventFinishedByAnotherReplicaMidwayLeavesNoSync()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        using var host = WithDeletionStateHook(factory, async () => Assert.Equal(1, await ExecuteAsync(
            connectionString,
            "UPDATE messaging.inbox_messages SET processed_at = now() WHERE consumer = 'messaging.coexistence-events'")));
        await InsertEventAsync(connectionString, Guid.NewGuid(), Guid.NewGuid(), new DateTimeOffset(2026, 10, 29, 15, 30, 0, TimeSpan.Zero));

        await host.Services.GetRequiredService<CoexistenceEventsProcessor>().ProcessBatchAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.history_syncs"));
        Assert.Equal(1, await ScalarAsync<int>(
            connectionString,
            "SELECT attempts FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events' AND processed_at IS NOT NULL"));
    }

    private static async Task<DateTimeOffset> ClaimedUntilAsync(string connectionString) =>
        new(
            await ScalarAsync<DateTime>(
                connectionString,
                "SELECT claimed_until AT TIME ZONE 'UTC' FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events'"),
            TimeSpan.Zero);

    // El host sin workers, con la guarda de eliminación envuelta: corre <paramref name="whileProcessing"/> con el mensaje ya
    // reclamado y la transacción del procesador abierta.
    private static WebApplicationFactory<Program> WithDeletionStateHook(QepApiFactory factory, Func<Task> whileProcessing) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            var real = services.Single(descriptor => descriptor.ServiceType == typeof(ITenantDeletionState));
            services.Remove(real);
            services.AddScoped<ITenantDeletionState>(provider => new HookedDeletionState(
                whileProcessing, (ITenantDeletionState)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!)));
        }));

    private sealed class HookedDeletionState(Func<Task> whileProcessing, ITenantDeletionState inner) : ITenantDeletionState
    {
        public async Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            await whileProcessing();
            return await inner.IsDeletionRequestedAsync(tenantId, cancellationToken);
        }
    }

    private static Task InsertEventAsync(string connectionString, Guid tenantId, Guid connectionId, DateTimeOffset occurredAt) =>
        InsertRawEventAsync(
            connectionString,
            JsonSerializer.Serialize(new { tenantId, connectionId, providerKey = "whatsapp", occurredAt }),
            occurredAt);

    // La fila que escribe IntegrationsEventPublisher en la misma transacción del cambio.
    private static async Task InsertRawEventAsync(string connectionString, string payload, DateTimeOffset? occurredAt = null) =>
        Assert.Equal(1, await ExecuteAsync(
            connectionString,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, processed_at, attempts)
            VALUES (@id, @eventName, @payload::jsonb, 'coexistence-events-tests', @occurredAt, now(), 0)
            """,
            ("id", Guid.NewGuid()), ("eventName", ConnectedEvent), ("payload", payload), ("occurredAt", occurredAt ?? DateTimeOffset.UtcNow)));
}
