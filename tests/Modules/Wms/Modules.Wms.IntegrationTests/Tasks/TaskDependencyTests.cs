using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Persistence;
using Npgsql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Las dependencias entre tareas y el estado <c>Blocked</c> (spec T5 §5.7) contra el esquema migrado: el gancho que libera a los
/// dependientes por cada camino que cierra una tarea, la carrera entre dos cierres, el orden de bloqueos y lo que ve un pod anterior. El primer
/// dependiente real llega con el <c>Pick</c> de T6: aquí el dependiente es un movimiento que nace <c>Blocked</c>.</summary>
public sealed class TaskDependencyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Floor(LedgerSetup S, Guid Reserve, Guid Picking);

    private static async Task<Floor> ArrangeAsync(Testcontainers.PostgreSql.PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await WmsLedgerSeeding.ArrangeAsync(database, factory);
        var picking = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 20);
        return new Floor(s, s.BinA, picking);
    }

    /// <summary>Un <c>Replenish</c> de una línea con su asignación abierta en la reserva (aparta con una llamada al ledger, como lo hará la
    /// asignación del pedido).</summary>
    private static async Task<WarehouseTask> ReplenishAsync(QepApiFactory factory, Floor floor, decimal quantity = 5, int lines = 1)
    {
        var s = floor.S;
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();
        var taskLines = new List<WarehouseTaskLine>();
        var shifts = new List<ReservationShift>();
        for (var index = 0; index < lines; index++)
        {
            var reservation = Reservation.OpenLocated(
                s.TenantId, s.OwnerId, s.WarehouseId, s.VariantId, floor.Reserve, null, quantity,
                InventoryDocumentTypes.Order, Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow);
            dbContext.Set<Reservation>().Add(reservation);
            shifts.Add(new ReservationShift(new StockKey(s.OwnerId, floor.Reserve, s.VariantId, null, StockStatus.Available), quantity));
            taskLines.Add(WarehouseTaskLine.Create(
                s.VariantId, null, StockStatus.Available, new LocationId(floor.Reserve), new LocationId(floor.Picking), quantity, reservation.Id));
        }

        var task = WarehouseTask.CreateReplenish(
            s.TenantId,
            $"T-{Guid.NewGuid():N}"[..32],
            new WarehouseId(s.WarehouseId),
            new OwnerId(s.OwnerId),
            taskLines,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        dbContext.Set<WarehouseTask>().Add(task);
        await ledger.PostAsync(
            new LedgerBatch(
                s.TenantId,
                Guid.CreateVersion7(),
                $"seed-{Guid.NewGuid():N}",
                new LedgerActor(Guid.Empty, LedgerActorType.System, null),
                [],
                [.. shifts.GroupBy(shift => shift.Key).Select(group => new ReservationShift(group.Key, group.Sum(shift => shift.Quantity)))]),
            Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return task;
    }

    private static async Task<WarehouseTask> BlockedOnAsync(QepApiFactory factory, Floor floor, params WarehouseTask[] dependencies)
    {
        var s = floor.S;
        var dependent = WarehouseTask.CreateBlocked(
            WarehouseTaskType.Move,
            s.TenantId,
            $"T-{Guid.NewGuid():N}"[..32],
            new WarehouseId(s.WarehouseId),
            new OwnerId(s.OwnerId),
            [Line(s, floor.Reserve, floor.Picking, 3)],
            TaskBlockedReason.WaitingReplenishment,
            TaskSourceType.Manual,
            null,
            DateTimeOffset.UtcNow);
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>();
        repository.Add(dependent);
        foreach (var dependency in dependencies)
        {
            repository.AddDependency(TaskDependency.Create(s.TenantId, dependent.Id, dependency.Id));
        }

        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        return dependent;
    }

    private static async Task<string> StatusOfAsync(Testcontainers.PostgreSql.PostgreSqlContainer database, WarehouseTask task) =>
        await ScalarAsync<string>(database, "SELECT status FROM wms.tasks WHERE id = @id", ("id", task.Id));

    // Por id sólo se reclama lo que «siguiente» ofreció: el trabajo nuevo del pool llega por ahí.
    private static async Task<TaskDto> ClaimNextAsync(HttpClient client, Guid warehouseId)
    {
        var response = await NextRawAsync(client, warehouseId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync<TaskDto>(response);
    }

    private static async Task<HttpResponseMessage> ConfirmAsync(HttpClient client, TaskDto task, decimal quantity)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = task.Lines[0].FromLocationId,
                toLocationId = task.Lines[0].ToLocationId,
                quantity,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task ConfirmingTheLastLineOfAReplenishUnblocksItsDependent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory);
        var replenish = await ReplenishAsync(factory, floor);
        var dependent = await BlockedOnAsync(factory, floor, replenish);
        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var claimed = await ClaimNextAsync(client, floor.S.WarehouseId);
        Assert.Equal(replenish.Id, claimed.Id);

        var response = await ConfirmAsync(client, claimed, 5);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reloaded = await ReloadAsync(factory, dependent);
        Assert.Equal((WarehouseTaskStatus.Ready, (TaskBlockedReason?)null), (reloaded.Status, reloaded.BlockedReason));
        Assert.NotNull(reloaded.ReleasedAt);
        Assert.Contains(History(reloaded), e => e.Kind == TaskEventKind.Unblocked && e.MemberId is null);
        // Una vez libre es una tarea más del pool.
        Assert.Equal(dependent.Id, (await ClaimNextAsync(client, floor.S.WarehouseId)).Id);
    }

    [Fact]
    public async Task TheLastLineOfAReplenishShortedUnblocksItsDependentToo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory);
        var replenish = await ReplenishAsync(factory, floor);
        var dependent = await BlockedOnAsync(factory, floor, replenish);
        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var claimed = await ClaimNextAsync(client, floor.S.WarehouseId);
        Assert.Equal(replenish.Id, claimed.Id);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{claimed.Id}/lines/{claimed.Lines[0].Id}/short")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = claimed.LeaseToken,
                quantityFound = 2,
                incidentType = "ShortMove",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Done", await StatusOfAsync(database, replenish));
        Assert.Equal("Ready", await StatusOfAsync(database, dependent));
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("cancel-line")]
    public async Task ACancelledReplenishLeavesItsDependentBlockedWithAnEvent(string path)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory);
        var replenish = await ReplenishAsync(factory, floor);
        var dependent = await BlockedOnAsync(factory, floor, replenish);
        var reloadedReplenish = await ReloadAsync(factory, replenish);

        var response = path == "cancel"
            ? await ActionRawAsync(
                floor.S.Manager, replenish.Id, "cancel", new { reason = "sin stock", version = reloadedReplenish.Version })
            : await ActionRawAsync(
                floor.S.Manager,
                replenish.Id,
                $"lines/{replenish.Lines[0].Id}/cancel",
                new { reason = "sin stock", version = reloadedReplenish.Version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Cancelled", await StatusOfAsync(database, replenish));
        var reloaded = await ReloadAsync(factory, dependent);
        Assert.Equal((WarehouseTaskStatus.Blocked, (TaskBlockedReason?)TaskBlockedReason.WaitingReplenishment), (reloaded.Status, reloaded.BlockedReason));
        Assert.Contains(reloaded.Events, e => e.Kind == TaskEventKind.Blocked && e.Detail == "dependencia cancelada");
        Assert.DoesNotContain(reloaded.Events, e => e.Kind == TaskEventKind.Unblocked);
    }

    [Fact]
    public async Task TwoDependenciesClosingAtOnceNeverLeaveTheDependentBlocked()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var (database, factory) = await OpenAsync();
            await using var _ = database;
            using var __ = factory;
            var floor = await ArrangeAsync(database, factory);
            var first = await ReplenishAsync(factory, floor);
            var second = await ReplenishAsync(factory, floor);
            var dependent = await BlockedOnAsync(factory, floor, first, second);
            var (_, firstClient) = await SeedOperatorAsync(factory);
            var (_, secondClient) = await SeedOperatorAsync(factory, SecondOperatorSubject);
            using var _f = firstClient;
            using var _s = secondClient;
            var claimedFirst = await ClaimNextAsync(firstClient, floor.S.WarehouseId);
            var claimedSecond = await ClaimNextAsync(secondClient, floor.S.WarehouseId);
            Assert.NotEqual(claimedFirst.Id, claimedSecond.Id);

            var responses = await Task.WhenAll(ConfirmAsync(firstClient, claimedFirst, 5), ConfirmAsync(secondClient, claimedSecond, 5));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal("Ready", await StatusOfAsync(database, dependent));
            Assert.Equal(
                1L,
                await ScalarAsync<long>(
                    database, "SELECT count(*) FROM wms.task_events WHERE task_id = @id AND kind = 'Unblocked'", ("id", dependent.Id)));
        }
    }

    [Fact]
    public async Task BlockedTasksAreNotInThePoolOrTheOldPodsBoard()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory);
        var replenish = await ReplenishAsync(factory, floor);
        var dependent = await BlockedOnAsync(factory, floor, replenish);
        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;

        // El pool sólo ofrece lo reclamable: con el Replenish tomado, la bloqueada no se ofrece.
        var first = await NextRawAsync(client, floor.S.WarehouseId);
        Assert.Equal(replenish.Id, (await ReadAsync<TaskDto>(first)).Id);
        var second = await NextRawAsync(client, floor.S.WarehouseId);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(replenish.Id, (await ReadAsync<TaskDto>(second)).Id);

        // Una bloqueada no se retiene ni se publica por la API: 422 con el estado de partida.
        var reloaded = await ReloadAsync(factory, dependent);
        var hold = await ActionRawAsync(floor.S.Manager, dependent.Id, "hold", new { reason = "no", version = reloaded.Version });
        Assert.Equal((HttpStatusCode)422, hold.StatusCode);
        Assert.Equal("Blocked", await StatusOfAsync(database, dependent));

        // El pool de un pod anterior (los valores que conoce) tampoco la ve: el índice del pool sólo cubre Ready y Assigned.
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                database, "SELECT count(*) FROM wms.tasks WHERE id = @id AND status IN ('Ready','Assigned')", ("id", dependent.Id)));
    }

    [Fact]
    public async Task TheBoardCountsBlockedEvenAtZero()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory);
        var url = $"{TasksUrl()}/summary?warehouseId={floor.S.WarehouseId}";

        var empty = await ReadAsync<TaskBoardDto>(await floor.S.Manager.GetAsync(url, Ct));
        Assert.Equal(0, empty.ByStatus.Single(slice => slice.Status == "Blocked").Count);
        Assert.Equal(0, empty.ByType.Single(slice => slice.Type == "Replenish").Open);

        var replenish = await ReplenishAsync(factory, floor);
        await BlockedOnAsync(factory, floor, replenish);
        var board = await ReadAsync<TaskBoardDto>(await floor.S.Manager.GetAsync(url, Ct));
        var page = await ReadAsync<TaskPageDto>(await floor.S.Manager.GetAsync($"{TasksUrl()}?warehouseId={floor.S.WarehouseId}", Ct));

        Assert.Equal(1, board.ByStatus.Single(slice => slice.Status == "Blocked").Count);
        Assert.Equal(1, board.ByType.Single(slice => slice.Type == "Replenish").Open);
        Assert.Equal(1, page.Counts.Blocked);
        Assert.Equal(2, page.Counts.All);
        Assert.Contains(page.Items, item => item.BlockedReason == "WaitingReplenishment" && item.AllowedActions.SequenceEqual(["changePriority", "cancel", "cancelLine"]));
    }

    [Fact]
    public async Task ABlockedTaskNeedsItsReasonAndAnOpenBlockedLineStillProtectsTheVariant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory);
        var replenish = await ReplenishAsync(factory, floor);
        var dependent = await BlockedOnAsync(factory, floor, replenish);

        // CK_tasks_blocked: la base no deja una bloqueada sin motivo.
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            database, "UPDATE wms.tasks SET blocked_reason = NULL WHERE id = @id", ("id", dependent.Id)));
        Assert.Equal("CK_tasks_blocked", error.ConstraintName);

        // Una tarea bloqueada con una línea abierta sigue usando la variante: Catalog no la borra (DA-37).
        await using var scope = factory.Services.CreateAsyncScope();
        var checker = scope.ServiceProvider.GetRequiredService<Modules.Catalog.Application.IVariantUsageChecker>();
        Assert.Contains(floor.S.VariantId, await checker.FindUsedAsync(floor.S.TenantId, [floor.S.VariantId], Ct));
    }

    [Fact]
    public async Task DeletingATaskDeletesItsDependencyRows()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory);
        var replenish = await ReplenishAsync(factory, floor);
        var dependent = await BlockedOnAsync(factory, floor, replenish);

        await ExecuteAsync(database, "DELETE FROM wms.task_events WHERE task_id = @id", ("id", dependent.Id));
        await ExecuteAsync(database, "DELETE FROM wms.tasks WHERE id = @id", ("id", dependent.Id));

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.task_dependencies"));
        // Una tarea no se espera a sí misma.
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            database,
            "INSERT INTO wms.task_dependencies (tenant_id, task_id, depends_on_task_id) VALUES (@t, @id, @id)",
            ("t", floor.S.TenantId),
            ("id", replenish.Id)));
        Assert.Equal("CK_task_dependencies_distinct", error.ConstraintName);
    }
}
