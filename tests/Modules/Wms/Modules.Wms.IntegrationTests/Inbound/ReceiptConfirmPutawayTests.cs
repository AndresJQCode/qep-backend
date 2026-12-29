using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.IntegrationTests.Tasks;
using Npgsql;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Lo que deja una recepción en el muelle genera sus tareas de almacenamiento dirigido en la misma transacción (spec T4 §5.2).
/// </summary>
public sealed class ReceiptConfirmPutawayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record PutawayRow(
        Guid Id,
        string Number,
        string Status,
        int Priority,
        Guid WarehouseId,
        Guid OwnerId,
        string SourceType,
        Guid? SourceId,
        Guid CreatedBy,
        Guid VariantId,
        Guid? LotId,
        decimal Quantity,
        Guid FromLocationId,
        string StockStatus,
        Guid? ToLocationId,
        Guid? AssignedMemberId);

    private static async Task<IReadOnlyList<PutawayRow>> PutawayTasksAsync(ReceivingFixture f)
    {
        await using var connection = new NpgsqlConnection(f.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT t.id, t.number, t.status, t.priority, t.warehouse_id, t.owner_id, t.source_type, t.source_id, t.created_by,
                   l.variant_id, l.lot_id, l.quantity_planned, l.from_location_id, l.stock_status, l.to_location_id, t.assigned_member_id
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Putaway' ORDER BY t.number
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<PutawayRow>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new PutawayRow(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt16(3),
                reader.GetGuid(4),
                reader.GetGuid(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7),
                reader.GetGuid(8),
                reader.GetGuid(9),
                reader.IsDBNull(10) ? null : reader.GetGuid(10),
                reader.GetDecimal(11),
                reader.GetGuid(12),
                reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetGuid(14),
                reader.IsDBNull(15) ? null : reader.GetGuid(15)));
        }

        return rows;
    }

    private sealed record Setup(ReceivingFixture F, Guid Variant, Guid LineId, InboundDocumentDto Document, ReceiptDto Receipt);

    private static async Task<Setup> ArrangeAsync(string code, decimal expected = 10, bool ownHost = false)
    {
        var f = await CreateAsync(ownHost: ownHost);
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var line = Line(variant, expected);
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(line).Id);
            return new Setup(f, variant, line.LineId, document, await f.StartReceiptAsync(document.Id));
        });
    }

    private static async Task<HttpResponseMessage> ResolveRawAsync(
        ReceivingFixture f, Guid incidentId, string resolution, string? lotCode = null, HttpClient? client = null)
    {
        var incident = (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{incidentId}", Ct))!;
        return await (client ?? f.Manager).PostAsJsonAsync(
            $"{f.Url}/incidents/{incidentId}/resolve", new { version = incident.Version, resolution, lotCode }, Ct);
    }

    [Fact]
    public async Task ConfirmGeneratesOneTaskPerVariantAndLotInTheSameTransaction()
    {
        var f = await CreateAsync();
        await using var _ = f;
        var plain = await f.VariantAsync("PA-1");
        var lotted = await f.VariantAsync("PA-2");
        var order = f.ConfirmedOrder(Line(plain, 10), Line(lotted, 8));
        var document = await f.OpenDocumentAsync(order.Id);
        await f.SetTrackingAsync(lotted, "Lot");
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, CountBody(plain, 4));
        await f.CountAsync(receipt.Id, CountBody(plain, 6));
        await f.CountAsync(receipt.Id, CountBody(lotted, 3, lot: "L1"));
        await f.CountAsync(receipt.Id, CountBody(lotted, 5, lot: "L2"));

        var confirmation = await f.ConfirmAsync(receipt.Id, receipt.Version);

        var tasks = await PutawayTasksAsync(f);
        Assert.Equal(3, tasks.Count);
        var dock = await f.DockAsync();
        var owner = await ScalarAsync<Guid>(f.Database, "SELECT owner_id FROM wms.inbound_documents WHERE id = @d", ("d", document.Id));
        Assert.All(
            tasks,
            task =>
            {
                Assert.Equal(("Ready", 5, f.WarehouseId, owner), (task.Status, task.Priority, task.WarehouseId, task.OwnerId));
                Assert.Equal(("Receipt", (Guid?)receipt.Id, Guid.Empty), (task.SourceType, task.SourceId, task.CreatedBy));
                Assert.Equal((dock, "Received", (Guid?)null, (Guid?)null), (task.FromLocationId, task.StockStatus, task.ToLocationId, task.AssignedMemberId));
            });
        Assert.Equal(1, tasks.Count(task => task.VariantId == plain && task.LotId is null && task.Quantity == 10m));
        Assert.Equal(1, tasks.Count(task => task.VariantId == lotted && task.LotId is not null && task.Quantity == 3m));
        Assert.Equal(1, tasks.Count(task => task.VariantId == lotted && task.LotId is not null && task.Quantity == 5m));
        Assert.Equal(3, tasks.Select(task => task.Number).Distinct().Count());
        // Lo que dejó la recepción y lo que las tareas llevan es lo mismo.
        Assert.Equal(10m, await f.OnHandAtDockAsync(plain, "Received"));
        Assert.Equal(8m, await f.OnHandAtDockAsync(lotted, "Received"));
        Assert.NotNull(confirmation.BatchId);
    }

    // BFF: la app dibuja la orden de compra de la tarea sin pedir la ficha del documento de entrada.
    [Fact]
    public async Task ThePutawayOfAConfirmedReceiptCarriesThePurchaseOrderNumber()
    {
        var s = await ArrangeAsync("SN-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var putaway = Assert.Single(await PutawayTasksAsync(s.F));

        var detail = await TaskApiSupport.GetAsync(s.F.Manager, putaway.Id);

        Assert.False(string.IsNullOrWhiteSpace(s.Document.SourceNumber));
        Assert.Equal(("Receipt", s.Document.SourceNumber), (detail.SourceType, detail.SourceNumber));
    }

    [Fact]
    public async Task RepeatingTheConfirmKeyDoesNotGenerateAgain()
    {
        var s = await ArrangeAsync("RK-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));

        var first = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);
        var second = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Single(await PutawayTasksAsync(s.F));
    }

    [Fact]
    public async Task AFailureSavingATaskRollsBackTheReceiptAndTheLedger()
    {
        // Host propio: la prueba deja un trigger en la base.
        var s = await ArrangeAsync("FS-1", ownHost: true);
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await ExecuteAsync(
            s.F.Database,
            """
            CREATE FUNCTION wms.fail_putaway_insert() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'putaway task could not be saved'; END $$;
            CREATE TRIGGER trg_fail_putaway_insert BEFORE INSERT ON wms.tasks
            FOR EACH ROW WHEN (NEW.type = 'Putaway') EXECUTE FUNCTION wms.fail_putaway_insert();
            """);

        var response = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("Counting", (await s.F.GetReceiptAsync(s.Receipt.Id)).Status);
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(0L, await ScalarAsync<long>(s.F.Database, "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'InboundDocument'"));
        Assert.Equal(0L, await ScalarAsync<long>(s.F.Database, "SELECT count(*) FROM wms.tasks WHERE type = 'Putaway'"));
    }

    [Fact]
    public async Task CompleteLotGeneratesTheTaskForTheCompletedQuantity()
    {
        var s = await ArrangeAsync("CL-9");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        // Nada entró al stock todavía: no hay qué almacenar.
        Assert.Empty(await PutawayTasksAsync(s.F));
        var missing = (await s.F.IncidentsOfAsync(s.Document.Id, "LotMissing"))[0].Id;
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var response = await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-9", client: other);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var task = Assert.Single(await PutawayTasksAsync(s.F));
        Assert.Equal((s.Variant, 3m, "Incident", (Guid?)missing), (task.VariantId, task.Quantity, task.SourceType, task.SourceId));
        Assert.NotNull(task.LotId);
    }

    [Fact]
    public async Task AcceptingALateCountGeneratesTheTask()
    {
        var s = await ArrangeAsync("LC-9");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var late = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3));
        Assert.Single(await PutawayTasksAsync(s.F));
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var response = await ResolveRawAsync(s.F, late.LateCountIncidentId!.Value, "AcceptIntoStock", client: other);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tasks = await PutawayTasksAsync(s.F);
        Assert.Equal(2, tasks.Count);
        var generated = tasks.Single(task => task.SourceType == "Incident");
        Assert.Equal((s.Variant, 3m, (Guid?)late.LateCountIncidentId), (generated.VariantId, generated.Quantity, generated.SourceId));
    }

    [Fact]
    public async Task AcceptingAnOverReceiptIntoStockGeneratesAnIncidentSourcedTask()
    {
        var s = await ArrangeAsync("OR-9");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var over = (await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt"))[0].Id;
        // Lo esperado ya generó su tarea; lo de más espera en cuarentena y no genera nada.
        var before = Assert.Single(await PutawayTasksAsync(s.F));
        Assert.Equal(("Receipt", 10m), (before.SourceType, before.Quantity));

        var response = await ResolveRawAsync(s.F, over, "AcceptIntoStock");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tasks = await PutawayTasksAsync(s.F);
        Assert.Equal(2, tasks.Count);
        var generated = tasks.Single(task => task.SourceType == "Incident");
        Assert.Equal((s.Variant, 2m, (Guid?)over, "Received"), (generated.VariantId, generated.Quantity, generated.SourceId, generated.StockStatus));
        Assert.Equal(12m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
    }

    [Fact]
    public async Task ReturningToSupplierGeneratesNothing()
    {
        var s = await ArrangeAsync("RS-9");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var over = (await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt"))[0].Id;
        var incident = (await s.F.Manager.GetFromJsonAsync<IncidentDto>($"{s.F.Url}/incidents/{over}", Ct))!;

        var response = await s.F.Manager.PostAsJsonAsync(
            $"{s.F.Url}/incidents/{over}/resolve", new { version = incident.Version, resolution = "ReturnToSupplier", note = "Se devuelve." }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(await PutawayTasksAsync(s.F));
    }

    [Fact]
    public async Task TheTaskIsOwnedByTheDocumentOwnerAndWarehouse()
    {
        var s = await ArrangeAsync("OW-9");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        var task = Assert.Single(await PutawayTasksAsync(s.F));
        var owner = await ScalarAsync<Guid>(s.F.Database, "SELECT owner_id FROM wms.inbound_documents WHERE id = @d", ("d", s.Document.Id));
        Assert.Equal((s.F.WarehouseId, owner), (task.WarehouseId, task.OwnerId));
    }

    [Fact]
    public async Task PutawayTasksSurviveTurningReceivingOff()
    {
        var s = await ArrangeAsync("OF-9");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var bin = (await CreateBinAsync(s.F.Manager, s.F.WarehouseId, "A", "A-01-01")).Id;
        await s.F.SetReceivingAsync(false);

        // La compuerta es de las escrituras de recepción, no de las tareas: la tarea se reclama y se confirma igual.
        var next = await s.F.Manager.PostAsJsonAsync($"{WmsUrl()}/tasks/next", new { warehouseId = s.F.WarehouseId, deviceId = "zebra-01" }, Ct);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        var task = (await next.Content.ReadFromJsonAsync<TaskDto>(Ct))!;
        Assert.Equal(bin, task.Lines[0].ToLocationId);
        var confirm = await PutawayTestSupport.ConfirmRawAsync(
            s.F.Manager, task, PutawayTestSupport.ConfirmBody(task, 10, to: bin));

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal(10m, await ScalarAsync<decimal>(
            s.F.Database,
            "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE location_id = @l AND variant_id = @v AND status = 'Available'",
            ("l", bin),
            ("v", s.Variant)));
    }

    // El orden de bloqueos (.claude/rules/wms.md): las tareas se numeran (task-seq) antes de la llamada al ledger, que bloquea los saldos.
    [Fact]
    public async Task TasksAreNumberedBeforeTheLedgerLocksBalances()
    {
        var calls = new List<string>();
        var f = await CreateWithCallLogAsync(calls);
        await using var _ = f;
        var variant = await f.VariantAsync("LO-9");
        var line = Line(variant, 10);
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(line).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, CountBody(variant, 10));
        lock (calls)
        {
            calls.Clear();
        }

        await f.ConfirmAsync(receipt.Id, receipt.Version);

        string[] seen;
        lock (calls)
        {
            seen = [.. calls];
        }

        var number = Array.IndexOf(seen, "task-number");
        var ledger = Array.IndexOf(seen, "ledger");
        Assert.True(number >= 0, "The putaway task was not numbered.");
        Assert.True(ledger >= 0, "The ledger was not called.");
        Assert.True(number < ledger, $"task-seq must be taken before the ledger: {string.Join(", ", seen)}");
    }

    private static async Task<ReceivingFixture> CreateWithCallLogAsync(List<string> calls)
    {
        var f = await CreateAsync(configure: services =>
        {
            Wrap<IWarehouseTaskRepository>(services, calls, nameof(IWarehouseTaskRepository.NextNumberAsync), "task-number");
            Wrap<IInventoryLedger>(services, calls, nameof(IInventoryLedger.PostAsync), "ledger");
        });
        return f;
    }

    // Reemplaza un servicio por un proxy que anota la llamada a un método y delega en el original.
    private static void Wrap<T>(IServiceCollection services, List<string> calls, string method, string label)
        where T : class
    {
        var original = services.Last(descriptor => descriptor.ServiceType == typeof(T));
        services.Remove(original);
        services.AddScoped(provider =>
        {
            var target = original.ImplementationFactory is not null
                ? (T)original.ImplementationFactory(provider)
                : (T)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!);
            var proxy = DispatchProxy.Create<T, CallLog<T>>();
            var log = (CallLog<T>)(object)proxy;
            log.Target = target;
            log.Calls = calls;
            log.Method = method;
            log.Label = label;
            return proxy;
        });
    }

    public class CallLog<T> : DispatchProxy
        where T : class
    {
        public T Target { get; set; } = null!;

        public List<string> Calls { get; set; } = null!;

        public string Method { get; set; } = string.Empty;

        public string Label { get; set; } = string.Empty;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == Method)
            {
                lock (Calls)
                {
                    Calls.Add(Label);
                }
            }

            try
            {
                return targetMethod!.Invoke(Target, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }
    }
}
