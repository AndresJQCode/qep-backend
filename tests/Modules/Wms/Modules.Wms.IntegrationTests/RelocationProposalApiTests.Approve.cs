using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Tasks;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.RelocationTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.10 y §6.11: aprobar crea las tareas <c>Move</c>.</summary>
public sealed partial class RelocationProposalApiTests
{
    private static string ApproveUrl(Guid warehouseId, Guid id, string tenantId = TenantId) =>
        $"{ProposalUrl(warehouseId, id, tenantId)}/approve";

    private static Task<HttpResponseMessage> ApproveRawAsync(HttpClient client, Guid warehouseId, Guid id, string? key = null) =>
        client.SendAsync(Post(ApproveUrl(warehouseId, id), key: key ?? Guid.NewGuid().ToString()), Ct);

    private static async Task<JsonElement> ApproveAsync(HttpClient client, Guid warehouseId, Guid id, string? key = null) =>
        await JsonAsync(await ApproveRawAsync(client, warehouseId, id, key), HttpStatusCode.OK);

    private static async Task<(Site Site, HttpClient Client, Guid Id)> ArrangeDraftAsync(
        PostgreSqlContainer database, QepApiFactory factory)
    {
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        var client = CreatePlanner(factory);
        var id = (await CalculateAsync(client, site.Warehouse)).GetProperty("id").GetGuid();
        return (site, client, id);
    }

    private static Task<long> TaskCountAsync(PostgreSqlContainer database) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks");

    private static async Task AssertStaleWithoutTasksAsync(
        PostgreSqlContainer database, HttpClient client, Guid warehouseId, Guid id, long tasksBefore)
    {
        var response = await ApproveRawAsync(client, warehouseId, id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.relocation.proposal_stale", await CodeOfAsync(response));
        Assert.Equal(tasksBefore, await TaskCountAsync(database));
        Assert.Equal("Stale", (await ReadProposalAsync(client, warehouseId, id)).GetProperty("status").GetString());
        Assert.Equal(
            "Stale", await ScalarAsync<string>(database, "SELECT status FROM wms.relocation_proposals WHERE id = @id", ("id", id)));
    }

    // Criterio 4.
    [Fact]
    public async Task ApprovingCreatesExactlyOneMoveTaskPerValidMove()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;

        var approved = await ApproveAsync(client, site.Warehouse, id);

        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, approved.GetProperty("resolvedAt").ValueKind);
        Assert.Equal(2, await TaskCountAsync(database));
        foreach (var move in MovesOf(approved))
        {
            var task = await TaskApiSupport.GetAsync(site.Setup.Manager, move.GetProperty("taskId").GetGuid());
            Assert.Equal("Move", task.Type);
            Assert.Equal("Ready", task.Status);
            Assert.Null(task.AssignedMemberId);
            Assert.Equal("Reubicación aprobada en Warehouse Studio", task.Note);
            var line = Assert.Single(task.Lines);
            Assert.Equal(move.GetProperty("variantId").GetGuid(), line.VariantId);
            Assert.Equal(move.GetProperty("fromLocationId").GetGuid(), line.FromLocationId);
            Assert.Equal(move.GetProperty("toLocationId").GetGuid(), line.ToLocationId);
            Assert.Equal(move.GetProperty("units").GetDecimal(), line.QuantityPlanned);
            Assert.Null(line.LotId);
        }

        var read = await ReadProposalAsync(client, site.Warehouse, id);
        Assert.Equal("Approved", read.GetProperty("status").GetString());
        Assert.Equal(approved.GetProperty("moves").GetRawText(), read.GetProperty("moves").GetRawText());
    }

    // Criterio 4: los inválidos no generan tarea.
    [Fact]
    public async Task ApprovingSkipsTheInvalidMovesAndSplitsTheLinesByLot()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory, fastByLot: true);
        await ActivateProfileAsync(factory, site.Warehouse);
        // Una Move manual sobre el producto lento deja su movimiento inválido.
        await CreateAsync(site.Setup.Manager, Body(site.Setup, [Line(site.Slow, site.Far3A, site.Far2A, 1)]));
        using var client = CreatePlanner(factory);
        var draft = await CalculateAsync(client, site.Warehouse);
        Assert.Equal(1, draft.GetProperty("validCount").GetInt32());
        Assert.Contains(
            MovesOf(draft), move => move.GetProperty("rejection").GetString() == "handling_unit_has_open_task");

        var approved = await ApproveAsync(client, site.Warehouse, draft.GetProperty("id").GetGuid());

        Assert.Equal(2, await TaskCountAsync(database));
        var valid = Assert.Single(MovesOf(approved), move => move.GetProperty("valid").GetBoolean());
        var invalid = Assert.Single(MovesOf(approved), move => !move.GetProperty("valid").GetBoolean());
        Assert.Equal(JsonValueKind.Null, invalid.GetProperty("taskId").ValueKind);
        var task = await TaskApiSupport.GetAsync(site.Setup.Manager, valid.GetProperty("taskId").GetGuid());
        Assert.Equal([("L-1", 6m), ("L-2", 2m)], task.Lines.Select(line => (line.LotCode!, line.QuantityPlanned)).Order());
    }

    // Criterio 4: repetir con la misma clave no crea más.
    [Fact]
    public async Task RepeatingTheApprovalWithTheSameKeyCreatesNoMoreTasks()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        var key = Guid.NewGuid().ToString();

        var first = await ApproveAsync(client, site.Warehouse, id, key);
        var repeated = await ApproveAsync(client, site.Warehouse, id, key);

        Assert.Equal(
            MovesOf(first).Select(move => move.GetProperty("taskId").GetGuid()),
            MovesOf(repeated).Select(move => move.GetProperty("taskId").GetGuid()));
        Assert.Equal(2, await TaskCountAsync(database));
    }

    [Fact]
    public async Task ApprovingAgainWithAnotherKeyIs409AlreadyResolved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await ApproveAsync(client, site.Warehouse, id);

        var response = await ApproveRawAsync(client, site.Warehouse, id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.relocation.already_resolved", await CodeOfAsync(response));
        Assert.Equal(2, await TaskCountAsync(database));
    }

    // Criterio 5.
    [Fact]
    public async Task ApprovingAnExpiredProposalIs409StaleAndCreatesNoTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await ExecuteAsync(
            database, "UPDATE wms.relocation_proposals SET expires_at = now() - interval '1 minute' WHERE id = @id", ("id", id));

        await AssertStaleWithoutTasksAsync(database, client, site.Warehouse, id, 0);

        // Repetir sigue dando 409 stale: ya quedó marcada.
        var again = await ApproveRawAsync(client, site.Warehouse, id);
        Assert.Equal("wms.relocation.proposal_stale", await CodeOfAsync(again));
    }

    [Fact]
    public async Task ApprovingAfterTheSourceChangedIs409StaleAndCreatesNoTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await CreateAsync(site.Setup.Manager, Body(site.Setup, [Line(site.Fast, site.Far1B, site.Far2A, 1)]));

        await AssertStaleWithoutTasksAsync(database, client, site.Warehouse, id, 1);
    }

    [Fact]
    public async Task ApprovingAfterTheStockChangedIs409StaleAndCreatesNoTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await StockAsync(factory, site.Setup, site.Far1B, 1);

        await AssertStaleWithoutTasksAsync(database, client, site.Warehouse, id, 0);
    }

    [Fact]
    public async Task ApprovingAfterTheProfileChangedIs409Stale()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await ActivateProfileAsync(factory, site.Warehouse);

        await AssertStaleWithoutTasksAsync(database, client, site.Warehouse, id, 0);
    }

    // DV-14: sin movimientos válidos queda aprobada y no crea tareas.
    [Fact]
    public async Task ApprovingWithoutValidMovesCreatesNoTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        // Una Move manual sobre cada origen deja todos los movimientos inválidos.
        await CreateAsync(
            site.Setup.Manager,
            Body(site.Setup, [Line(site.Fast, site.Far1B, site.Far2A, 1), Line(site.Slow, site.Far3A, site.Far2A, 1)]));
        using var client = CreatePlanner(factory);
        var draft = await CalculateAsync(client, site.Warehouse);
        Assert.Equal(0, draft.GetProperty("validCount").GetInt32());
        var id = draft.GetProperty("id").GetGuid();

        var approved = await ApproveAsync(client, site.Warehouse, id);

        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(1, await TaskCountAsync(database));
        Assert.Equal(
            "0",
            await ScalarAsync<string>(
                database,
                "SELECT changed_fields::jsonb ->> 'taskCount' FROM audit.entries WHERE action = 'wms.relocation.approved' AND resource_id = @id",
                ("id", id.ToString())));
    }

    // Criterio 6: quién, cuándo y cuántas tareas.
    [Fact]
    public async Task TheApprovalIsAuditedWithWhoWhenAndHowManyTasks()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;

        var approved = await ApproveAsync(client, site.Warehouse, id);

        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.relocation.approved", id.ToString()));
        Assert.Equal(
            $"{SubjectId}|2|2|1",
            await ScalarAsync<string>(
                database,
                """
                SELECT actor_id::text || '|' || (changed_fields::jsonb ->> 'taskCount') || '|' || (changed_fields::jsonb ->> 'validCount')
                    || '|' || (changed_fields::jsonb ->> 'profileVersion')
                FROM audit.entries WHERE action = 'wms.relocation.approved' AND resource_id = @id
                """,
                ("id", id.ToString())));
        var when = await ScalarAsync<DateTime>(
            database, "SELECT occurred_at FROM audit.entries WHERE action = 'wms.relocation.approved' AND resource_id = @id", ("id", id.ToString()));
        Assert.Equal(approved.GetProperty("resolvedAt").GetDateTimeOffset().UtcDateTime, when, TimeSpan.FromMilliseconds(1));
        var taskIds = await ScalarAsync<string>(
            database,
            "SELECT changed_fields::jsonb ->> 'taskIds' FROM audit.entries WHERE action = 'wms.relocation.approved' AND resource_id = @id",
            ("id", id.ToString()));
        Assert.Equal(
            MovesOf(approved).Select(move => move.GetProperty("taskId").GetGuid().ToString()), taskIds.Split(','));
    }

    [Fact]
    public async Task EachCreatedTaskIsAuditedAsTaskCreated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;

        var approved = await ApproveAsync(client, site.Warehouse, id);

        foreach (var move in MovesOf(approved))
        {
            var taskId = move.GetProperty("taskId").GetGuid().ToString();
            Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.task.created", taskId));
            Assert.Equal(
                id.ToString(),
                await ScalarAsync<string>(
                    database,
                    "SELECT changed_fields::jsonb ->> 'relocationProposalId' FROM audit.entries WHERE action = 'wms.task.created' AND resource_id = @id",
                    ("id", taskId)));
        }
    }

    [Fact]
    public async Task ApproveNeedsBothPermissions()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        using var withoutTasks = OperatingProfileTestSupport.CreateIntelligence(factory);
        using var withoutIntelligence = CreateClient(
            factory, SubjectId, TenantId, WmsPermissions.IntelligenceRead, WmsPermissions.TaskManage);

        var first = await ApproveRawAsync(withoutTasks, site.Warehouse, id);
        var second = await ApproveRawAsync(withoutIntelligence, site.Warehouse, id);

        Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        Assert.Equal(0, await TaskCountAsync(database));
    }

    [Fact]
    public async Task ApproveOfAnotherWarehouseIs404AndOfAnotherTenantIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        var other = await CreateWarehouseAsync(site.Setup.Manager, "MED");

        var elsewhere = await ApproveRawAsync(client, other.Id, id);
        var foreignTenant = await client.SendAsync(
            Post(ApproveUrl(site.Warehouse, id, OtherTenantId), key: Guid.NewGuid().ToString()), Ct);
        var unknownWarehouse = await ApproveRawAsync(client, Guid.CreateVersion7(), id);
        var withoutKey = await client.SendAsync(Post(ApproveUrl(site.Warehouse, id)), Ct);

        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        Assert.Equal("wms.relocation.proposal_not_found", await CodeOfAsync(elsewhere));
        Assert.Equal(HttpStatusCode.Forbidden, foreignTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknownWarehouse.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutKey.StatusCode);
        Assert.Equal(0, await TaskCountAsync(database));
    }

    [Fact]
    public async Task TwoApprovalsAtOnceCreateTheTasksOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;

        var responses = await Task.WhenAll(
            ApproveRawAsync(client, site.Warehouse, id), ApproveRawAsync(client, site.Warehouse, id));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(response => response.StatusCode).Order());
        var conflict = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("wms.relocation.already_resolved", await CodeOfAsync(conflict));
        Assert.Equal(2, await TaskCountAsync(database));
    }

    // La tarea Move no cambió: el operario la toma y la confirma como cualquier otra.
    [Fact]
    public async Task AMoveTaskFromAProposalRunsLikeAnyMove()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (site, client, id) = await ArrangeDraftAsync(database, factory);
        using var _c = client;
        await ApproveAsync(client, site.Warehouse, id);
        var (_, worker) = await SeedOperatorAsync(factory);
        using var _w = worker;
        var next = await NextRawAsync(worker, site.Warehouse);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        var task = await ReadAsync<TaskDto>(next);
        var line = Assert.Single(task.Lines);

        using var confirm = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{line.Id}/confirm")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = line.FromLocationId,
                toLocationId = line.ToLocationId,
                quantity = line.QuantityPlanned,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        confirm.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await worker.SendAsync(confirm, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Equal(
            1,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Task' AND reason = 'InternalMove' AND to_location_id = @to",
                ("to", line.ToLocationId!.Value)));
        Assert.Equal(
            line.QuantityPlanned,
            await ScalarAsync<decimal>(
                database, "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE location_id = @to", ("to", line.ToLocationId!.Value)));
    }
}
