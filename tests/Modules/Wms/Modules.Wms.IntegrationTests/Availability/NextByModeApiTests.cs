using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>Spec 2026-11-30 §5.1 y §7.6 (R2) contra el esquema real: «Siguiente tarea» según el modo del tipo. Mismo contrato (la tarea o
/// 204); cambia qué se ofrece. Un tipo <c>Automatic</c> sólo devuelve lo asignado (por un supervisor o por la oferta del motor de R4, que
/// prueba <c>AutoAssignmentEngineTests</c>).</summary>
public sealed class NextByModeApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(LedgerSetup Setup, TaskDto Task, Guid Worker, HttpClient Client)> ArrangeMoveAsync(
        Testcontainers.PostgreSql.PostgreSqlContainer database, QepApiFactory factory, string? mode)
    {
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        var task = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)]));
        if (mode is not null)
        {
            var response = await s.Manager.PutAsJsonAsync(
                $"{WmsUrl()}/settings/assignment", new { assignmentModes = new[] { new { type = "Move", mode } }, version = 0 }, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var (worker, client) = await SeedOperatorAsync(factory);
        return (s, task, worker, client);
    }

    [Fact]
    public async Task FreeTypeBehavesAsToday()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, task, _, client) = await ArrangeMoveAsync(database, factory, "Free");

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(task.Id, (await ReadAsync<TaskDto>(next)).Id);
    }

    [Fact]
    public async Task ManualTypeIsNotOfferedFromThePool()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, task, worker, client) = await ArrangeMoveAsync(database, factory, "Manual");

        var fromThePool = await NextRawAsync(client, s.WarehouseId);
        var assigned = await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });
        var mine = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.NoContent, fromThePool.StatusCode);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal(assigned.Id, (await ReadAsync<TaskDto>(mine)).Id);
    }

    [Fact]
    public async Task AutomaticTypeReturnsOnlyTheAssigned()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, task, worker, client) = await ArrangeMoveAsync(database, factory, "Automatic");

        var fromThePool = await NextRawAsync(client, s.WarehouseId);
        await ActionAsync(s.Manager, task.Id, "assign", new { memberId = worker, version = task.Version });
        var mine = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.NoContent, fromThePool.StatusCode);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal(task.Id, (await ReadAsync<TaskDto>(mine)).Id);
    }

    [Fact]
    public async Task ATypeAssignedToAnotherIsNeverOffered()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (s, task, _, client) = await ArrangeMoveAsync(database, factory, "Manual");
        var (other, _) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        await ActionAsync(s.Manager, task.Id, "assign", new { memberId = other, version = task.Version });

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.NoContent, next.StatusCode);
    }
}
