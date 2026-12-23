using Microsoft.Extensions.DependencyInjection;
using Modules.Ai.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Ai.IntegrationTests.AiApiHarness;

namespace Modules.Ai.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.6: los barridos de sesiones no tocan nada de una empresa con la eliminación pedida; el purgador borra sus filas. Cada
/// prueba siembra lo mismo en dos empresas y sólo la que no se está eliminando cambia.
/// </summary>
public sealed class AiSessionSweeperTenantDeletionTests
{
    private static readonly Guid Kept = Guid.Parse(AiApiHarness.TenantId);
    private static readonly Guid Deleted = Guid.Parse(OtherTenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnIdleSessionOfATenantBeingDeletedIsNotClosed()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = await OpenHostAsync(connectionString, TenantModuleKeys.All);
        var quiet = DateTimeOffset.UtcNow - AiSessionTimings.Default.IdleAfter - TimeSpan.FromHours(1);
        var kept = await SeedSessionAsync(connectionString, Kept, quiet);
        var deleted = await SeedSessionAsync(connectionString, Deleted, quiet);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Deleted);

        await SweepAsync(factory, sweeper => sweeper.SweepIdleAsync(Ct));

        Assert.Equal("Abandoned", await SessionStatusAsync(connectionString, kept));
        Assert.Equal("Live", await SessionStatusAsync(connectionString, deleted));
    }

    [Fact]
    public async Task ManyIdleSessionsOfATenantBeingDeletedDoNotHoldBackTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = await OpenHostAsync(connectionString, TenantModuleKeys.All);
        var oldest = DateTimeOffset.UtcNow - AiSessionTimings.Default.IdleAfter - TimeSpan.FromDays(2);
        for (var i = 0; i < AiSessionSweeper.BatchSize; i++)
        {
            await SeedSessionAsync(connectionString, Deleted, oldest.AddMinutes(i));
        }

        var kept = await SeedSessionAsync(connectionString, Kept, DateTimeOffset.UtcNow - AiSessionTimings.Default.IdleAfter - TimeSpan.FromHours(1));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Deleted);

        await SweepAsync(factory, sweeper => sweeper.SweepIdleAsync(Ct));

        Assert.Equal("Abandoned", await SessionStatusAsync(connectionString, kept));
        Assert.Equal(
            (long?)AiSessionSweeper.BatchSize,
            await ScalarAsync<long>(connectionString, "SELECT count(*) FROM ai.sessions WHERE tenant_id = @tenant AND status = 'Live'", ("tenant", Deleted)));
    }

    [Fact]
    public async Task WithTheModuleOffTheSessionOfATenantBeingDeletedIsNotInterrupted()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = await OpenHostAsync(connectionString, []);
        var kept = await SeedSessionAsync(connectionString, Kept, DateTimeOffset.UtcNow);
        var deleted = await SeedSessionAsync(connectionString, Deleted, DateTimeOffset.UtcNow);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Deleted);

        await SweepAsync(factory, sweeper => sweeper.SweepDisabledModuleAsync(Ct));

        Assert.Equal("Interrupted", await SessionStatusAsync(connectionString, kept));
        Assert.Equal("Live", await SessionStatusAsync(connectionString, deleted));
    }

    /// <summary>
    /// Cada delegación se siembra con una conversación real de su empresa que no la apunta (<c>automation_delegation_id</c> nulo): sigue
    /// siendo huérfana y la señal <c>ReleaseRun</c> sí puede salir, porque <c>AiDelegationSweep</c> sólo encola si la conversación existe. Una
    /// conversación inventada dejaría la prueba pasando aunque la señal saliera. La empresa que se conserva es el control: sin su fila
    /// <c>ReleaseRun</c>, «0 filas» en la otra pasaría por cualquier motivo.
    /// </summary>
    [Fact]
    public async Task AnOrphanDelegationOfATenantBeingDeletedIsNotInterrupted()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = await OpenHostAsync(connectionString, TenantModuleKeys.All);
        var (kept, keptConversation) = await SeedOrphanDelegationAsync(connectionString, Kept);
        var (deleted, deletedConversation) = await SeedOrphanDelegationAsync(connectionString, Deleted);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Deleted);

        await SweepAsync(factory, sweeper => sweeper.SweepOrphanDelegationsAsync(Ct));

        Assert.Equal("Interrupted", await DelegationStatusAsync(connectionString, kept));
        Assert.Equal(1L, await ReleaseRunSignalsAsync(connectionString, Kept, keptConversation));
        Assert.Equal(0L, await ReleaseRunSignalsAsync(connectionString, Deleted, deletedConversation));
        Assert.Equal("Live", await DelegationStatusAsync(connectionString, deleted));
    }

    /// <summary>
    /// Una pasada del barrido toma una sola tanda (<c>BatchSize</c>) por la más vieja: si las delegaciones de la empresa en eliminación
    /// ocuparan la tanda, la de la otra no volvería a interrumpirse. Un solo barrido, a propósito: varias esconderían ese retraso.
    /// </summary>
    [Fact]
    public async Task ManyOrphanDelegationsOfATenantBeingDeletedDoNotHoldBackTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = await OpenHostAsync(connectionString, TenantModuleKeys.All);
        var oldest = DateTimeOffset.UtcNow - TimeSpan.FromDays(2);
        var stuck = new List<(Guid Delegation, Guid Conversation)>();
        for (var i = 0; i < AiSessionSweeper.BatchSize; i++)
        {
            stuck.Add(await SeedOrphanDelegationAsync(connectionString, Deleted, oldest.AddMinutes(i)));
        }

        var (kept, keptConversation) = await SeedOrphanDelegationAsync(connectionString, Kept, DateTimeOffset.UtcNow - TimeSpan.FromHours(1));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Deleted);

        await SweepAsync(factory, sweeper => sweeper.SweepOrphanDelegationsAsync(Ct));

        Assert.Equal("Interrupted", await DelegationStatusAsync(connectionString, kept));
        Assert.Equal(1L, await ReleaseRunSignalsAsync(connectionString, Kept, keptConversation));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(connectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @tenant", ("tenant", Deleted)));
        Assert.Equal(
            (long)AiSessionSweeper.BatchSize,
            await ScalarAsync<long>(connectionString, "SELECT count(*) FROM messaging.bot_delegations WHERE tenant_id = @tenant AND status = 'Live'", ("tenant", Deleted)));
    }

    private static async Task<(Guid Delegation, Guid Conversation)> SeedOrphanDelegationAsync(
        string connectionString, Guid tenantId, DateTimeOffset? startedAt = null)
    {
        var id = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        var connectionId = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO messaging.conversations (id, tenant_id, connection_id, wa_id, profile_name, status, unread_count,
                last_inbound_at, last_activity_at, created_at, updated_at, version)
            VALUES (@conversation, @tenant, @connection, '573001112233', 'Laura Gómez', 'Open', 1, now(), now(), now(), now(), 1)
            """,
            ("conversation", conversationId), ("tenant", tenantId), ("connection", connectionId));
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO messaging.bot_delegations (id, tenant_id, conversation_id, connection_id, chatbot_id, run_id, node_id, agent_id, brief,
                status, started_at)
            VALUES (@id, @tenant, @conversation, @connection, gen_random_uuid(), gen_random_uuid(), 'ai-agent-1', gen_random_uuid(),
                    '{"objective":"x"}', 'Live', @started)
            """,
            ("id", id), ("tenant", tenantId), ("conversation", conversationId), ("connection", connectionId),
            ("started", startedAt ?? DateTimeOffset.UtcNow));
        return (id, conversationId);
    }

    private static async Task<long> ReleaseRunSignalsAsync(string connectionString, Guid tenantId, Guid conversationId) =>
        await ScalarAsync<long>(
            connectionString,
            "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @tenant AND conversation_id = @conversation AND kind = 'ReleaseRun'",
            ("tenant", tenantId), ("conversation", conversationId));

    private static Task<string?> DelegationStatusAsync(string connectionString, Guid id) =>
        ScalarAsync<string>(connectionString, "SELECT status FROM messaging.bot_delegations WHERE id = @id", ("id", id));

    private static async Task<QepApiFactory> OpenHostAsync(string connectionString, IEnumerable<TenantModuleKey> modules)
    {
        var factory = new QepApiFactory(
            connectionString,
            TenantDeletionTestSupport.RemoveTenantDeletionWorker,
            new Dictionary<string, string> { ["Ai:Workers:Enabled"] = "false" });
        var keys = modules.ToList();
        await SeedTenantAsync(factory, keys);
        await SeedTenantAsync(factory, keys, OtherTenantId);
        return factory;
    }

    private static async Task SweepAsync(QepApiFactory factory, Func<AiSessionSweeper, Task<int>> sweep)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await sweep(scope.ServiceProvider.GetRequiredService<AiSessionSweeper>());
    }

    private static async Task<Guid> SeedSessionAsync(string connectionString, Guid tenantId, DateTimeOffset updatedAt)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO ai.sessions (id, tenant_id, conversation_id, connection_id, agent_id, agent_version_id, status, started_at, updated_at, origin)
            VALUES (@id, @tenant, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'Live', @at, @at, 'Connection')
            """,
            ("id", id), ("tenant", tenantId), ("at", updatedAt));
        return id;
    }

    private static Task<string?> SessionStatusAsync(string connectionString, Guid id) =>
        ScalarAsync<string>(connectionString, "SELECT status FROM ai.sessions WHERE id = @id", ("id", id));
}
