using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary><c>POST /tasks/putaway</c> (spec T4 D-8): el supervisor devuelve a una tarea lo que quedó <c>Received</c> en el muelle sin
/// tarea (por ejemplo porque canceló la que lo llevaba). No depende de <c>receiving_enabled</c>.</summary>
public sealed class PutawayRescueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Body(Guid warehouseId, params (Guid Variant, decimal Quantity)[] lines) =>
        new
        {
            warehouseId,
            note = "Rescate",
            lines = lines.Select(line => new { variantId = line.Variant, quantity = line.Quantity }).ToArray(),
        };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, object body, string? key = null, string tenant = TenantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl(tenant)}/putaway") { Content = JsonContent.Create(body) };
        if (key != "")
        {
            request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        }

        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task CreatesAPutawayTaskFromTheDockForTheLines()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var bin = await CreateStorageBinAsync(s, "S-01", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);

        // La recepción nunca se encendió (no hay fila en wms.settings): el rescate es del supervisor y no depende de ese ajuste.
        var response = await PostAsync(s.Manager, Body(s.WarehouseId, (s.VariantId, 6), (s.VariantId, 4)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var task = await ReadAsync<TaskDto>(response);
        Assert.Equal(("Putaway", "Ready", "Manual", "Rescate"), (task.Type, task.Status, task.SourceType, task.Note));
        Assert.Null(task.SourceId);
        Assert.Equal(5, task.Priority);
        Assert.Equal([6m, 4m], task.Lines.Select(line => line.QuantityPlanned));
        Assert.All(task.Lines, line =>
        {
            Assert.Equal((s.Receiving, "Received"), (line.FromLocationId, line.StockStatus));
            Assert.Null(line.ToLocationId);
            Assert.Empty(line.SuggestedLocations);
        });
        Assert.EndsWith(task.Id.ToString(), response.Headers.Location!.ToString(), StringComparison.Ordinal);
        // Lo creó el supervisor, no el sistema.
        Assert.NotEqual(Guid.Empty, await ScalarAsync<Guid>(database, "SELECT created_by FROM wms.tasks WHERE id = @id", ("id", task.Id)));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.task.created", task.Id.ToString()));

        // Y se ejecuta como cualquier almacenamiento dirigido: sugiere al reclamar y deja disponible en el bin.
        using var client = await OperatorAsync(factory);
        var claimed = await NextAsync(client, s.WarehouseId);
        Assert.Equal(task.Id, claimed.Id);
        Assert.Equal(bin, claimed.Lines[0].ToLocationId);
        var confirm = await ConfirmRawAsync(client, claimed, ConfirmBody(claimed, 6));
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal(6m, await OnHandAtAsync(database, bin, s.VariantId, StockStatus.Available));
    }

    [Fact]
    public async Task IsIdempotentByKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var key = Guid.NewGuid().ToString();
        var body = Body(s.WarehouseId, (s.VariantId, 5));

        var first = await PostAsync(s.Manager, body, key);
        var second = await PostAsync(s.Manager, body, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        // La respuesta guardada se repite con 200 (regla de las rutas IK).
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((await ReadAsync<TaskDto>(first)).Id, (await ReadAsync<TaskDto>(second)).Id);
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE type = 'Putaway'"));
    }

    [Fact]
    public async Task NeedsTheIdempotencyKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await PostAsync(s.Manager, Body(s.WarehouseId, (s.VariantId, 5)), key: "");

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks"));
    }

    [Fact]
    public async Task NeedsTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var operatorClient = await OperatorAsync(factory);

        var response = await PostAsync(operatorClient, Body(s.WarehouseId, (s.VariantId, 5)));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks"));
    }

    [Fact]
    public async Task ForeignWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SeedTenantAsync(factory, OtherTenantId);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);

        // Una bodega de otro tenant, con la ruta del propio tenant del que pregunta, y una que no existe: las dos 403, nunca 404.
        var foreign = await PostAsync(stranger, Body(s.WarehouseId, (s.VariantId, 5)), tenant: OtherTenantId);
        var missing = await PostAsync(s.Manager, Body(Guid.NewGuid(), (s.VariantId, 5)));
        // Y la ruta de un tenant que no es el del llamador.
        var wrongRoute = await PostAsync(stranger, Body(s.WarehouseId, (s.VariantId, 5)));

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrongRoute.StatusCode);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ANonPositiveQuantityIs422(decimal quantity)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await PostAsync(s.Manager, Body(s.WarehouseId, (s.VariantId, quantity)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
    }

    [Fact]
    public async Task NoLinesIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await PostAsync(s.Manager, Body(s.WarehouseId));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
    }
}
