using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Npgsql;
using static Modules.Wms.IntegrationTests.Tasks.HandlingUnitPutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T4b §5.7 (D-6): <c>POST /tasks/putaway</c> con <c>handlingUnitId</c> crea <b>un</b> <c>Putaway</c> manual de placa para una placa
/// lista que se quedó sin tarea; exactamente uno de <c>lines</c> o <c>handlingUnitId</c>.</summary>
public sealed class HandlingUnitPutawayRescueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object PlacaBody(Guid warehouseId, Guid handlingUnitId, Guid? ownerId = null) =>
        new { warehouseId, ownerId, note = "Rescate de placa", handlingUnitId };

    /// <summary>Hoy <see cref="WmsAuthorization"/> ignora el alcance (fase 3): esta la simula negando un dueño, para probar que el handler pregunta por
    /// el alcance de la placa antes de delatar con un 422 que existe.</summary>
    private sealed class OwnerScopedAuthorization(ITenantModules tenantModules, DeniedOwner denied) : WmsAuthorization(tenantModules)
    {
        public override Task EnsureAsync(
            IExecutionContext ctx, Guid tenantId, string permission, Guid? ownerId = null, Guid? warehouseId = null, CancellationToken ct = default) =>
            denied.OwnerId is { } owner && ownerId == owner
                ? throw Denied()
                : base.EnsureAsync(ctx, tenantId, permission, ownerId, warehouseId, ct);
    }

    private sealed class DeniedOwner
    {
        public Guid? OwnerId { get; set; }
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl(TenantId)}/putaway") { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    private static Task<long> PutawayCountAsync(Testcontainers.PostgreSql.PostgreSqlContainer database) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE type = 'Putaway'");

    [Fact]
    public async Task CreatesOneTaskForThePlaca()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));

        var response = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, unit));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var task = await ReadAsync<TaskDto>(response);
        Assert.Equal(("Putaway", "Manual", "Rescate de placa", s.OwnerId), (task.Type, task.SourceType, task.Note, task.OwnerId));
        var line = Assert.Single(task.Lines);
        Assert.Equal(((Guid?)null, (Guid?)unit, 1m, s.Receiving, "Received"), (line.VariantId, line.HandlingUnitId, line.QuantityPlanned, line.FromLocationId, line.StockStatus));
        Assert.Equal(unit, Assert.Single(task.HandlingUnits!).Id);
    }

    [Fact]
    public async Task ForeignPlacaIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await PutawayCountAsync(database));
    }

    [Fact]
    public async Task OtherWarehouseIs422Invalid()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));
        var other = await CreateWarehouseAsync(s.Manager, "MED");

        var otherWarehouse = await PostAsync(s.Manager, PlacaBody(other.Id, unit));
        var otherOwner = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, unit, ownerId: Guid.NewGuid()));

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.handling_unit.invalid"), (otherWarehouse.StatusCode, await CodeOfAsync(otherWarehouse)));
        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.handling_unit.invalid"), (otherOwner.StatusCode, await CodeOfAsync(otherOwner)));
        Assert.Equal(0L, await PutawayCountAsync(database));
    }

    [Fact]
    public async Task APlacaOutOfTheCallersScopeIs403Not422()
    {
        var denied = new DeniedOwner();
        var (database, factory) = await OpenAsync(configureServices: services =>
            services.AddScoped<WmsAuthorization>(provider => new OwnerScopedAuthorization(provider.GetRequiredService<ITenantModules>(), denied)));
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));
        var other = await CreateWarehouseAsync(s.Manager, "MED");
        // Desde aquí quien llama no alcanza al dueño de la placa: ni otra bodega ni otro dueño le confirman que la placa existe.
        denied.OwnerId = s.OwnerId;

        var otherWarehouse = await PostAsync(s.Manager, PlacaBody(other.Id, unit));
        var otherOwner = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, unit, ownerId: Guid.NewGuid()));
        var missing = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, Guid.NewGuid()));

        Assert.Equal(
            (HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
            (otherWarehouse.StatusCode, otherOwner.StatusCode, missing.StatusCode));
        Assert.Equal(
            (await CodeOfAsync(missing), await CodeOfAsync(missing)),
            (await CodeOfAsync(otherWarehouse), await CodeOfAsync(otherOwner)));
        Assert.Equal(0L, await PutawayCountAsync(database));
    }

    [Fact]
    public async Task NotReadyIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(
            database, factory, s, new PlacaContent(s.VariantId, 6), new PlacaContent(s.VariantId, 2, StockStatus.Quarantine));

        var response = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, unit));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.task.handling_unit_not_ready"), (response.StatusCode, await CodeOfAsync(response)));
        Assert.Equal(0L, await PutawayCountAsync(database));
    }

    [Fact]
    public async Task OpenTaskIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));
        var open = await SeedPlacaPutawayAsync(factory, s, unit);

        var response = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, unit));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await ProblemAsync(response);
        Assert.Equal(
            ("wms.task.handling_unit_has_open_task", open.Id),
            (problem.GetProperty("code").GetString(), problem.GetProperty("taskId").GetGuid()));
        Assert.Equal(1L, await PutawayCountAsync(database));
    }

    [Fact]
    public async Task LinesAndPlacaTogetherIs422ValidationFailed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));

        var both = await PostAsync(
            s.Manager, new { warehouseId = s.WarehouseId, handlingUnitId = unit, lines = new[] { new { variantId = s.VariantId, quantity = 1m } } });
        var neither = await PostAsync(s.Manager, new { warehouseId = s.WarehouseId });

        foreach (var response in new[] { both, neither })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var problem = await ProblemAsync(response);
            Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
            var errors = problem.GetProperty("errors");
            Assert.True(errors.TryGetProperty("Lines", out var linesErrors), errors.ToString());
            Assert.True(errors.TryGetProperty("HandlingUnitId", out var unitErrors), errors.ToString());
        }

        Assert.Equal(0L, await PutawayCountAsync(database));
    }

    [Fact]
    public async Task NeedsTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));
        using var operatorClient = await OperatorAsync(factory);

        var response = await PostAsync(operatorClient, PlacaBody(s.WarehouseId, unit));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await PutawayCountAsync(database));
    }

    [Fact]
    public async Task WritesAuditInTheSameTransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));

        var response = await PostAsync(s.Manager, PlacaBody(s.WarehouseId, unit));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var task = await ReadAsync<TaskDto>(response);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.task.created", task.Id.ToString()));
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT changed_fields::text FROM audit.entries WHERE action = 'wms.task.created' AND resource_id = @id", connection);
        command.Parameters.AddWithValue("id", task.Id.ToString());
        var fields = (string)(await command.ExecuteScalarAsync(Ct))!;
        Assert.Contains("handlingUnitId", fields, StringComparison.Ordinal);
        Assert.Contains(unit.ToString(), fields, StringComparison.Ordinal);
    }
}
