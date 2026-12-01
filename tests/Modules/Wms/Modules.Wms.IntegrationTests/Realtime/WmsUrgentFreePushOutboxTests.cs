using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Realtime;

/// <summary>
/// Spec WMS 2026-11-28 §4.7 (producer side): when a task nobody holds turns urgent and the tenant's setting is <c>WarehouseOperators</c>,
/// <c>WmsUnitOfWork</c> writes one <c>wms.task.urgent-free.v1</c> per operator in the same transaction. «Operators» are the active members
/// with the task type's permission <b>and</b> <c>wms.document.read</c>, minus whoever made the change; the directory is a fixed double so
/// the roles of the members do not matter. With the setting off (the default, no row) nothing is written and the directory is never asked.
/// </summary>
public sealed class WmsUrgentFreePushOutboxTests
{
    private const string UrgentFreeEvent = "wms.task.urgent-free.v1";
    private const string NoticeEvent = "wms.task.notice.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record UrgentFree(Guid TenantId, Guid MemberId, Guid TaskId, Guid WarehouseId, Guid EventId);

    private static async Task<IReadOnlyList<UrgentFree>> UrgentFreeAsync(PostgreSqlContainer database)
    {
        var json = await ScalarAsync<string>(
            database,
            "SELECT coalesce(jsonb_agg(payload ORDER BY occurred_at, id), '[]'::jsonb)::text FROM platform.outbox_messages WHERE event_name = @name",
            ("name", UrgentFreeEvent));
        using var document = JsonDocument.Parse(json);
        return
        [
            .. document.RootElement.EnumerateArray().Select(item => new UrgentFree(
                item.GetProperty("tenantId").GetGuid(),
                item.GetProperty("memberId").GetGuid(),
                item.GetProperty("taskId").GetGuid(),
                item.GetProperty("warehouseId").GetGuid(),
                item.GetProperty("eventId").GetGuid())),
        ];
    }

    private static Task<long> CountAsync(PostgreSqlContainer database, string eventName) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM platform.outbox_messages WHERE event_name = @name", ("name", eventName));

    private static async Task SetPushAsync(HttpClient manager, string mode, long version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{WmsUrl()}/settings/task-push")
        {
            Content = JsonContent.Create(new { urgentFreeTaskPush = mode, version }),
        };
        request.Headers.Add("X-Qep-Client", "web");
        var response = await manager.SendAsync(request, Ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> PriorityEventOfAsync(PostgreSqlContainer database, Guid taskId) =>
        await ScalarAsync<Guid>(
            database,
            "SELECT id FROM wms.task_events WHERE task_id = @task AND kind = 'PriorityChanged' ORDER BY recorded_at DESC, id DESC LIMIT 1",
            ("task", taskId));

    private static async Task<(LedgerSetup S, TaskDto Task, Guid Actor)> ArrangeAsync2(
        PostgreSqlContainer database, QepApiFactory factory, Guid? assignTo = null)
    {
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var task = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)], assignTo: assignTo));
        var actor = await ScalarAsync<Guid>(
            database,
            "SELECT id FROM tenancy.memberships WHERE tenant_id = @tenant AND user_id = @user",
            ("tenant", s.TenantId), ("user", Guid.Parse(SubjectId)));
        return (s, task, actor);
    }

    [Fact]
    public async Task PushOnlyUrgentIsSentWhenTheSettingIsWarehouseOperators()
    {
        var members = new FixedDirectory();
        var (database, factory) = await OpenAsync(configureServices: members.Register);
        await using var _ = database;
        using var __ = factory;
        var (s, task, actor) = await ArrangeAsync2(database, factory);
        var (worker, other, onlyPerformer) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        members.Grant(WmsPermissions.PutawayPerform, worker, other, actor, onlyPerformer);
        members.Grant(WmsPermissions.DocumentRead, worker, other, actor);
        await SetPushAsync(s.Manager, "WarehouseOperators", 0);

        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = task.Version });

        var messages = await UrgentFreeAsync(database);
        // The actor is left out, and the one who can perform but not read documents is not an operator of the board.
        Assert.Equal(new[] { worker, other }.Order().ToArray(), messages.Select(message => message.MemberId).Order().ToArray());
        Assert.DoesNotContain(messages, message => message.MemberId == actor || message.MemberId == onlyPerformer);
        var priorityEvent = await PriorityEventOfAsync(database, task.Id);
        Assert.All(messages, message =>
        {
            Assert.Equal((s.TenantId, task.Id, s.WarehouseId, priorityEvent), (message.TenantId, message.TaskId, message.WarehouseId, message.EventId));
        });
        // A free task has no assignee: the bell stays untouched.
        Assert.Equal(0, await CountAsync(database, NoticeEvent));
    }

    // Spec 2026-11-30, revisión I-2 de R2 (a confirmar por el owner): con el tipo en Manual o Automatic «Siguiente tarea» ya no ofrece la
    // tarea libre, así que nadie recibe el push; ni siquiera se pregunta por los operarios.
    [Theory]
    [InlineData("Manual")]
    [InlineData("Automatic")]
    public async Task PushOnlyUrgentIsNotSentWhenTheTypeIsNotFree(string assignmentMode)
    {
        var members = new FixedDirectory();
        var (database, factory) = await OpenAsync(configureServices: members.Register);
        await using var _ = database;
        using var __ = factory;
        var (s, task, actor) = await ArrangeAsync2(database, factory);
        members.Grant(WmsPermissions.PutawayPerform, Guid.CreateVersion7(), actor);
        members.Grant(WmsPermissions.DocumentRead, Guid.CreateVersion7(), actor);
        await SetPushAsync(s.Manager, "WarehouseOperators", 0);
        var modes = await s.Manager.PutAsJsonAsync(
            $"{WmsUrl()}/settings/assignment", new { assignmentModes = new[] { new { type = "Move", mode = assignmentMode } }, version = 1 }, Ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, modes.StatusCode);

        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = task.Version });

        Assert.Equal(0, await CountAsync(database, UrgentFreeEvent));
        Assert.Empty(members.Asked);
    }

    [Fact]
    public async Task PushOnlyUrgentIsNotSentWhenTheSettingIsOff()
    {
        var members = new FixedDirectory();
        var (database, factory) = await OpenAsync(configureServices: members.Register);
        await using var _ = database;
        using var __ = factory;
        var (s, task, actor) = await ArrangeAsync2(database, factory);
        members.Grant(WmsPermissions.PutawayPerform, Guid.CreateVersion7(), actor);
        members.Grant(WmsPermissions.DocumentRead, Guid.CreateVersion7(), actor);

        // Default: no row. Then an explicit Off.
        var raised = await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = task.Version });
        Assert.Equal(0, await CountAsync(database, UrgentFreeEvent));
        await SetPushAsync(s.Manager, "Off", 0);
        var lowered = await ActionAsync(s.Manager, task.Id, "priority", new { priority = 1, urgent = false, version = raised.Version });
        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = lowered.Version });

        Assert.Equal(0, await CountAsync(database, UrgentFreeEvent));
        // Cost zero in the steady state: the operators are never looked up when nobody is going to be told.
        Assert.Empty(members.Asked);
    }

    [Fact]
    public async Task AssigneeOfAnUrgentTaskGetsTheBellRegardlessOfTheSetting()
    {
        var members = new FixedDirectory();
        var (database, factory) = await OpenAsync(configureServices: members.Register);
        await using var _ = database;
        using var __ = factory;
        var (s, task, _) = await ArrangeAsync2(database, factory);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        workerClient.Dispose();
        var assigned = await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });
        members.Grant(WmsPermissions.PutawayPerform, Guid.CreateVersion7());
        members.Grant(WmsPermissions.DocumentRead, Guid.CreateVersion7());

        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = assigned.Version });

        // The setting is off (no row) and the bell notice is there anyway; the push-only path is not involved.
        var urgent = await ScalarAsync<long>(
            database,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = @name AND payload ->> 'kind' = 'Urgent' AND payload ->> 'memberId' = @member",
            ("name", NoticeEvent), ("member", worker.ToString()));
        Assert.Equal(1, urgent);
        Assert.Equal(0, await CountAsync(database, UrgentFreeEvent));
        Assert.Empty(members.Asked);
    }

    [Fact]
    public async Task ActorOfTheChangeIsNotNotified()
    {
        var members = new FixedDirectory();
        var (database, factory) = await OpenAsync(configureServices: members.Register);
        await using var _ = database;
        using var __ = factory;
        var (s, task, actor) = await ArrangeAsync2(database, factory);
        members.Grant(WmsPermissions.PutawayPerform, actor);
        members.Grant(WmsPermissions.DocumentRead, actor);
        await SetPushAsync(s.Manager, "WarehouseOperators", 0);

        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = task.Version });

        Assert.Equal(0, await CountAsync(database, UrgentFreeEvent));
    }

    [Fact]
    public async Task MoreThanTwoHundredOperatorsAreCapped()
    {
        var members = new FixedDirectory();
        var (database, factory) = await OpenAsync(configureServices: members.Register);
        await using var _ = database;
        using var __ = factory;
        var (s, task, _) = await ArrangeAsync2(database, factory);
        var crowd = Enumerable.Range(0, 250).Select(_ => Guid.CreateVersion7()).ToArray();
        members.Grant(WmsPermissions.PutawayPerform, crowd);
        members.Grant(WmsPermissions.DocumentRead, crowd);
        await SetPushAsync(s.Manager, "WarehouseOperators", 0);

        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = task.Version });

        Assert.Equal(200, await CountAsync(database, UrgentFreeEvent));
    }

    [Fact]
    public async Task AnOperatorLookupFailureNeverFailsThePriorityChange()
    {
        var members = new FixedDirectory { Throws = true };
        var (database, factory) = await OpenAsync(configureServices: members.Register);
        await using var _ = database;
        using var __ = factory;
        var (s, task, _) = await ArrangeAsync2(database, factory);
        await SetPushAsync(s.Manager, "WarehouseOperators", 0);

        var changed = await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = task.Version });

        Assert.True(changed.Urgent);
        Assert.Equal(0, await CountAsync(database, UrgentFreeEvent));
    }

    /// <summary>A fixed directory of members: who holds each permission. Names are empty and every member can perform.</summary>
    private sealed class FixedDirectory : IWmsMemberDirectory
    {
        private readonly ConcurrentDictionary<string, Guid[]> _byPermission = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _asked = new();

        public bool Throws { get; init; }

        public IReadOnlyCollection<string> Asked => _asked;

        public void Register(IServiceCollection services)
        {
            services.RemoveAll<IWmsMemberDirectory>();
            services.AddSingleton<IWmsMemberDirectory>(this);
        }

        public void Grant(string permission, params Guid[] members) => _byPermission[permission] = members;

        public Task<IReadOnlyList<Guid>> ListWithPermissionAsync(Guid tenantId, string permission, CancellationToken ct)
        {
            _asked.Enqueue(permission);
            return Throws
                ? throw new InvalidOperationException("Tenancy is down.")
                : Task.FromResult<IReadOnlyList<Guid>>(_byPermission.GetValueOrDefault(permission) ?? []);
        }

        public Task<bool> CanPerformAsync(Guid tenantId, Guid memberId, string permission, CancellationToken ct) => Task.FromResult(true);

        public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
