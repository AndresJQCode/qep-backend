using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Realtime;

/// <summary>Spec 2026-11-28 §4.4: el productor. <c>WmsUnitOfWork</c> escribe <c>wms.task.notice.v1</c>, un mensaje por miembro, en la misma
/// transacción que el cambio de la tarea.</summary>
public sealed class WmsTaskNoticeOutboxTests
{
    private const string NoticeEvent = "wms.task.notice.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Notice(Guid TenantId, Guid MemberId, Guid TaskId, string TaskNumber, Guid WarehouseId, string Kind, Guid EventId);

    private static async Task<IReadOnlyList<Notice>> NoticesAsync(PostgreSqlContainer database)
    {
        var json = await ScalarAsync<string>(
            database,
            "SELECT coalesce(jsonb_agg(payload ORDER BY occurred_at, id), '[]'::jsonb)::text FROM platform.outbox_messages WHERE event_name = @name",
            ("name", NoticeEvent));
        using var document = JsonDocument.Parse(json);
        return
        [
            .. document.RootElement.EnumerateArray().Select(item => new Notice(
                item.GetProperty("tenantId").GetGuid(),
                item.GetProperty("memberId").GetGuid(),
                item.GetProperty("taskId").GetGuid(),
                item.GetProperty("taskNumber").GetString()!,
                item.GetProperty("warehouseId").GetGuid(),
                item.GetProperty("kind").GetString()!,
                item.GetProperty("eventId").GetGuid())),
        ];
    }

    private static async Task<(LedgerSetup S, Guid Destination, TaskDto Task, Guid Worker, Guid Other)> ArrangeAsync2(
        PostgreSqlContainer database, QepApiFactory factory, Guid? assignTo = null)
    {
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        var (other, otherClient) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        workerClient.Dispose();
        otherClient.Dispose();
        var task = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)], assignTo: assignTo == Guid.Empty ? worker : assignTo));
        return (s, destination, task, worker, other);
    }

    private static Task<Guid> AssignedEventOfAsync(PostgreSqlContainer database, Guid taskId, Guid? member = null) =>
        ScalarAsync<Guid>(
            database,
            "SELECT id FROM wms.task_events WHERE task_id = @task AND kind = 'Assigned' ORDER BY recorded_at DESC, id DESC LIMIT 1",
            ("task", taskId));

    [Fact]
    public async Task AssignWritesOneTaskNoticeInTheSameTransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, worker, _) = await ArrangeAsync2(database, factory);

        await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });

        var notice = Assert.Single(await NoticesAsync(database));
        Assert.Equal((s.TenantId, worker, task.Id, task.Number, s.WarehouseId, "Assigned"),
            (notice.TenantId, notice.MemberId, notice.TaskId, notice.TaskNumber, notice.WarehouseId, notice.Kind));
        // El hecho de la historia que lo causó: el mismo commit dejó el evento Assigned y el aviso.
        Assert.Equal(await AssignedEventOfAsync(database, task.Id), notice.EventId);
    }

    [Fact]
    public async Task ReassignWritesAnUnassignedNoticeForThePreviousAssigneeAndAnAssignedOneForTheNew()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, worker, other) = await ArrangeAsync2(database, factory);
        var assigned = await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });

        await ActionAsync(s.Manager, task.Id, "assign", new { memberId = other, version = assigned.Version });

        var notices = await NoticesAsync(database);
        Assert.Equal(3, notices.Count);
        Assert.Contains(notices, value => value.MemberId == worker && value.Kind == "Unassigned");
        Assert.Contains(notices, value => value.MemberId == other && value.Kind == "Assigned");
        // Un segundo asignado posterior es otro aviso: otro hecho de la historia, otra llave.
        Assert.Equal(2, notices.Where(value => value.Kind == "Assigned").Select(value => value.EventId).Distinct().Count());
    }

    [Fact]
    public async Task UnassignWritesAnUnassignedNotice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, worker, _) = await ArrangeAsync2(database, factory);
        var assigned = await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });

        await ActionAsync(s.Manager, task.Id, "unassign", new { version = assigned.Version });

        var last = (await NoticesAsync(database))[^1];
        Assert.Equal((worker, "Unassigned"), (last.MemberId, last.Kind));
    }

    [Fact]
    public async Task UrgentOnAnAssignedTaskWritesAnUrgentNotice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, worker, _) = await ArrangeAsync2(database, factory);
        var assigned = await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });

        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = assigned.Version });

        var last = (await NoticesAsync(database))[^1];
        Assert.Equal((worker, "Urgent"), (last.MemberId, last.Kind));
    }

    [Fact]
    public async Task UrgentOnAFreeTaskCreatesNoEntry()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, _, _) = await ArrangeAsync2(database, factory);

        await ActionAsync(s.Manager, task.Id, "priority", new { priority = 7, urgent = true, version = task.Version });

        // Sin asignado no hay a quién ponerle una entrada en la campana: sólo el push de S4, según el ajuste del tenant.
        Assert.Empty(await NoticesAsync(database));
    }

    [Fact]
    public async Task HoldingAnAssignedTaskWritesNoNotice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, worker, _) = await ArrangeAsync2(database, factory);
        var assigned = await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });
        var before = (await NoticesAsync(database)).Count;

        await ActionAsync(s.Manager, task.Id, "hold", new { version = assigned.Version, reason = "mañana" });

        // Held y Cancelled sólo van en vivo: la campana no los lleva.
        Assert.Equal(before, (await NoticesAsync(database)).Count);
    }

    [Fact]
    public async Task CreatingATaskAlreadyAssignedAndPublishedWritesAnAssignedNotice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, worker, _) = await ArrangeAsync2(database, factory, assignTo: Guid.Empty);

        var notice = Assert.Single(await NoticesAsync(database));
        Assert.Equal((worker, task.Id, "Assigned"), (notice.MemberId, notice.TaskId, notice.Kind));
        Assert.Equal(s.WarehouseId, notice.WarehouseId);
    }

    [Fact]
    public async Task FailedSaveWritesNoNotice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, _, task, worker, _) = await ArrangeAsync2(database, factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var tasks = scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>();
        var loaded = await tasks.GetAsync(s.TenantId, task.Id, Ct);
        Assert.NotNull(loaded);
        loaded.Assign(worker, Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        // Otra petición ganó: la versión de la fila ya no es la que esta unidad leyó, así que el guardado se rechaza.
        await ExecuteAsync(database, "UPDATE wms.tasks SET version = version + 1 WHERE id = @id", ("id", task.Id));

        await Assert.ThrowsAsync<BuildingBlocks.Application.RequestConcurrencyException>(() => unitOfWork.SaveChangesAsync(Ct));

        Assert.Empty(await NoticesAsync(database));
    }
}
