using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;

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
        var flat = await AddOutboxAsync(lease, "projects.cut.ready.v1", $$"""{"tenantId":"{{tenant}}","projectName":"Portal"}""");
        var nested = await AddOutboxAsync(lease, "tenancy.tenant-created.v1", $$$"""{"tenantId":{"value":"{{{tenant}}}"}}""");
        Guid[] others =
        [
            await AddOutboxAsync(lease, "projects.cut.ready.v1", $$"""{"tenantId":"{{other}}"}"""),
            await AddOutboxAsync(lease, "wholesale.distributor-invited.v1", $$"""{"tenantId":"{{other}}","buyerTenantId":"{{tenant}}"}"""),
            await AddOutboxAsync(
                lease, "geography.city_synonym.resolved.v1",
                $$"""{"operatorTenantId":"{{other}}","occurrences":[{"tenantId":"{{tenant}}"}]}"""),
        ];

        await PurgeAsync(lease, tenant);

        Assert.Equal(others.Order(), (await ExistingAsync(lease, [flat, nested, .. others])).Order());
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
        var payload = $$"""{"tenantId":"{{tenant}}"}""";
        var notClaimed = await AddOutboxAsync(lease, eventName, payload);
        var processed = await AddOutboxAsync(lease, eventName, payload);
        foreach (var consumer in consumers)
        {
            await AddInboxAsync(lease, schema, consumer, processed, processed: true);
        }

        var waiting = new List<Guid> { notClaimed };
        // El inbox de Audit no admite un processed_at nulo: su fila sólo existe cuando ya proyectó.
        if (schema != "audit")
        {
            var claimed = await AddOutboxAsync(lease, eventName, payload);
            foreach (var consumer in consumers)
            {
                await AddInboxAsync(lease, schema, consumer, claimed, processed: false);
            }

            waiting.Add(claimed);
        }

        if (consumers.Length > 1)
        {
            foreach (var consumer in consumers)
            {
                var halfDone = await AddOutboxAsync(lease, eventName, payload);
                await AddInboxAsync(lease, schema, consumer, halfDone, processed: true);
                waiting.Add(halfDone);
            }
        }

        await PurgeAsync(lease, tenant);

        Assert.Equal(waiting.Order(), (await ExistingAsync(lease, [processed, .. waiting])).Order());
    }

    // Una auditoría que la proyección apartó tiene processed_at y no está en audit.entries: el outbox es su única copia.
    [Fact]
    public async Task ASetAsideAuditIsKeptAndDoesNotHoldThePurgeOpen()
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        var payload = $$"""{"tenantId":"{{tenant}}"}""";
        var setAside = await AddOutboxAsync(lease, "platform.audit.recorded.v1", payload);
        await AddInboxAsync(lease, "audit", "audit.projection", setAside, processed: true);
        await SetAsideAsync(lease, setAside);
        var projected = await AddOutboxAsync(lease, "platform.audit.recorded.v1", payload);
        await AddInboxAsync(lease, "audit", "audit.projection", projected, processed: true);

        await PurgeAsync(lease, tenant);

        Assert.Equal([setAside], await ExistingAsync(lease, [setAside, projected]));
        Assert.Equal(0, await PurgeAsync(lease, tenant));
    }

    [Fact]
    public async Task APendingMessageOfAnotherConsumerIsDeleted()
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        var pending = await AddOutboxAsync(lease, "projects.milestone.due.v1", $$"""{"tenantId":"{{tenant}}"}""");

        await PurgeAsync(lease, tenant);

        Assert.Empty(await ExistingAsync(lease, [pending]));
    }

    [Fact]
    public async Task ItReturnsHowManyRowsItFound()
    {
        await using var lease = await TenancyTestDatabase.RentAsync();
        var tenant = Guid.CreateVersion7();
        await AddOutboxAsync(lease, "projects.cut.ready.v1", $$"""{"tenantId":"{{tenant}}"}""");
        await AddOutboxAsync(lease, "platform.audit.recorded.v1", $$"""{"tenantId":"{{tenant}}"}""");

        // Encontró las dos aunque retenga la auditoría sin proyectar; después sólo queda esa.
        Assert.Equal(2, await PurgeAsync(lease, tenant));
        Assert.Equal(1, await PurgeAsync(lease, tenant));
        Assert.Equal(0, await PurgeAsync(lease, Guid.CreateVersion7()));
    }

    private static async Task<int> PurgeAsync(PooledLease lease, Guid tenantId)
    {
        await using var scope = lease.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITenantOutboxPurge>()
            .PurgeAsync(tenantId, TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> AddOutboxAsync(PooledLease lease, string eventName, string payload)
    {
        var id = Guid.CreateVersion7();
        await using var scope = lease.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({id}, {eventName}, {payload}::jsonb, 'test', now(), 0)
            """,
            TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>La fila del inbox de <paramref name="consumer"/>; sin <paramref name="processed"/>, reclamada y sin terminar.</summary>
    private static async Task AddInboxAsync(PooledLease lease, string schema, string consumer, Guid messageId, bool processed)
    {
        await using var scope = lease.Factory.Services.CreateAsyncScope();
        // El esquema sale de los casos de arriba; Audit no tiene columna de intentos.
        var sql = schema == "audit"
            ? "INSERT INTO audit.inbox_messages (consumer, message_id, processed_at) VALUES ({0}, {1}, CASE WHEN {2} THEN now() END)"
            : $"INSERT INTO {schema}.inbox_messages (consumer, message_id, processed_at, attempts) VALUES ({{0}}, {{1}}, CASE WHEN {{2}} THEN now() END, 1)";
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlRawAsync(
            sql, [consumer, messageId, processed], TestContext.Current.CancellationToken);
    }

    private static async Task SetAsideAsync(PooledLease lease, Guid messageId)
    {
        await using var scope = lease.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"UPDATE audit.inbox_messages SET set_aside_at = now() WHERE message_id = {messageId}",
            TestContext.Current.CancellationToken);
    }

    private static async Task<List<Guid>> ExistingAsync(PooledLease lease, Guid[] ids)
    {
        await using var scope = lease.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM platform.outbox_messages WHERE id = ANY({ids})")
            .ToListAsync(TestContext.Current.CancellationToken);
    }
}
