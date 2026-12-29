using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TenantModuleKey = Modules.Tenancy.Domain.TenantModuleKey;
using TenantModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Messaging;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Spec WMS 2026-11-28 §3 y §4: los eventos de inventario detenidos, de punta a punta. Un evento que falla diez veces queda detenido;
/// reintentarlo después de arreglar la causa lo aplica y deja avanzar al documento; descartarlo lo marca procesado sin efecto, audita,
/// dice qué no se aplicó y deja pasar los siguientes. Todo exige <c>wms.inventory_event.manage</c> con el módulo prendido.
/// </summary>
public sealed class InventoryEventStopsApiTests
{
    private const string Created = "quotations.order.created.v1";

    private static readonly Guid Tenant = Guid.Parse(TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string StopsUrl(string tenantId = TenantId) => $"{WmsUrl(tenantId)}/inventory/stopped-events";

    private static HttpClient Admin(QepApiFactory factory) => CreateClient(factory, SubjectId, TenantId, WmsPermissions.InventoryEventsManage);

    // Host propio: cambia servicios del contenedor.
    private static async Task<(TestDatabase Database, QepApiFactory Factory, Applier Applier)> OpenAsync(
        IEnumerable<TenantModuleKey>? modules = null)
    {
        var applier = new Applier();
        var (database, factory) = await WmsApiHarness.OpenAsync(modules, services => services.AddScoped<IInventoryEventApplier>(_ => applier));
        return await DisposeOnFailureAsync(() => DisposeHostAsync(factory, database), async () =>
        {
            // Quien actúa necesita su membresía activa: la acción se le atribuye (WmsCaller). Es admin, así que también recibe el aviso.
            await SeedCallerMembershipAsync(factory);
            return (database, factory, applier);
        });
    }

    private static DateTimeOffset Recent(int seconds = 0) => DateTimeOffset.UtcNow.AddMinutes(-5).AddSeconds(seconds);

    private static async Task<Guid> PublishAsync(
        TestDatabase database, Guid documentId, long version, DateTimeOffset occurredAt, Guid? lineId = null, decimal quantity = 2m,
        Guid? variantId = null)
    {
        var id = Guid.CreateVersion7();
        var lines = lineId is { } line
            ? string.Create(CultureInfo.InvariantCulture, $$"""[{"lineId":"{{line}}","variantId":"{{variantId ?? Guid.CreateVersion7()}}","quantity":{{quantity}}}]""")
            : "[]";
        var payload = string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"tenantId":"{{Tenant}}","orderId":"{{documentId}}","version":{{version}},"occurredAt":"{{occurredAt:O}}","awaitingWholesaleApproval":false,"lines":{{lines}}}""");
        await ExecuteAsync(
            database,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES (@id, @event, @payload::jsonb, @correlation, @occurredAt, 0)
            """,
            ("id", id),
            ("event", Created),
            ("payload", payload),
            ("correlation", documentId.ToString("D", CultureInfo.InvariantCulture)),
            ("occurredAt", occurredAt));
        return id;
    }

    // Lleva el mensaje hasta su detención: diez fallas, cada una tras vencer la espera del reintento.
    private static async Task StopAsync(QepApiFactory factory, TestDatabase database)
    {
        var processor = factory.Services.GetRequiredService<WmsInventoryEventsProcessor>();
        for (var attempt = 0; attempt < InventoryRetryCurve.MaxAttempts; attempt++)
        {
            await processor.ProcessBatchAsync(Ct);
            await ExecuteAsync(
                database,
                "UPDATE wms.inbox_messages SET claimed_until = now() - interval '1 second' WHERE processed_at IS NULL AND claimed_until < '9000-01-01'");
        }
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    private static async Task<Guid> OnlyStopIdAsync(TestDatabase database) =>
        await ScalarAsync<Guid>(database, "SELECT id FROM wms.inventory_event_stops WHERE status = 'Stopped'");

    [Fact]
    public async Task RetryAfterFixingTheCauseAppliesTheEventAndLetsTheDocumentAdvance()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var documentId = Guid.CreateVersion7();
        var stuck = await PublishAsync(database, documentId, 1, Recent());
        var next = await PublishAsync(database, documentId, 2, Recent(1));
        applier.FailAlways(stuck);
        await StopAsync(factory, database);
        var stopId = await OnlyStopIdAsync(database);
        using var client = Admin(factory);

        // Arreglada la causa, un administrador lo reintenta.
        applier.Fix(stuck);
        var response = await client.PostAsync($"{StopsUrl()}/{stopId}/retry", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOfAsync(response);
        Assert.Equal("Retried", body.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("resolvedByMemberId").ValueKind);
        Assert.Equal(0, await ScalarAsync<int>(database, "SELECT attempts FROM wms.inbox_messages WHERE message_id = @id", ("id", stuck)));

        var processor = factory.Services.GetRequiredService<WmsInventoryEventsProcessor>();
        await processor.ProcessBatchAsync(Ct);
        Assert.Equal([stuck], applier.Applied);
        await processor.ProcessBatchAsync(Ct);
        Assert.Equal([stuck, next], applier.Applied);
        Assert.Equal(1, await ScalarAsync<int>(database, "SELECT attempts FROM wms.inbox_messages WHERE message_id = @id", ("id", stuck)));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.inventory_event.retried", stopId.ToString()));
    }

    [Fact]
    public async Task DiscardMarksTheMessageProcessedWithoutEffectAuditsAndLetsTheNextOnesThrough()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var documentId = Guid.CreateVersion7();
        var lineId = Guid.CreateVersion7();
        var stuck = await PublishAsync(database, documentId, 1, Recent(), lineId, quantity: 3m);
        var next = await PublishAsync(database, documentId, 2, Recent(1));
        applier.FailAlways(stuck);
        await StopAsync(factory, database);
        var stopId = await OnlyStopIdAsync(database);
        using var client = Admin(factory);

        var response = await client.PostAsJsonAsync($"{StopsUrl()}/{stopId}/discard", new { reason = "The stock was adjusted by hand." }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOfAsync(response);
        Assert.Equal("Discarded", body.GetProperty("stop").GetProperty("status").GetString());
        Assert.Equal("The stock was adjusted by hand.", body.GetProperty("stop").GetProperty("resolutionReason").GetString());
        // Lo que quedó sin aplicar: el documento, el evento y sus líneas.
        var notApplied = body.GetProperty("notApplied");
        Assert.Equal("Order", notApplied.GetProperty("documentType").GetString());
        Assert.Equal(documentId, notApplied.GetProperty("documentId").GetGuid());
        Assert.Equal(Created, notApplied.GetProperty("eventName").GetString());
        var line = Assert.Single(notApplied.GetProperty("lines").EnumerateArray());
        Assert.Equal(lineId, line.GetProperty("lineId").GetGuid());
        Assert.Equal(3m, line.GetProperty("quantity").GetDecimal());

        Assert.NotNull(await ScalarAsync<DateTime?>(database, "SELECT processed_at FROM wms.inbox_messages WHERE message_id = @id", ("id", stuck)));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.inventory_event.discarded", stopId.ToString()));

        // El descartado no se aplica jamás; el siguiente del documento pasa.
        var processor = factory.Services.GetRequiredService<WmsInventoryEventsProcessor>();
        await processor.ProcessBatchAsync(Ct);
        Assert.Equal([next], applier.Applied);
        Assert.Equal(InventoryRetryCurve.MaxAttempts, applier.Calls(stuck));
    }

    [Fact]
    public async Task DiscardWithoutAReasonIs422ValidationFailedWithTheField()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        applier.FailAlways(stuck);
        await StopAsync(factory, database);
        var stopId = await OnlyStopIdAsync(database);
        using var client = Admin(factory);

        foreach (var reason in new[] { null, "  ", new string('x', 501) })
        {
            var response = await client.PostAsJsonAsync($"{StopsUrl()}/{stopId}/discard", new { reason }, Ct);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("validation.failed", await CodeOfAsync(response));
        }

        // Nada cambió: sigue detenido y sin procesar.
        Assert.Equal("Stopped", await ScalarAsync<string>(database, "SELECT status FROM wms.inventory_event_stops WHERE id = @id", ("id", stopId)));
        Assert.Null(await ScalarAsync<DateTime?>(database, "SELECT processed_at FROM wms.inbox_messages WHERE message_id = @id", ("id", stuck)));
    }

    [Fact]
    public async Task ARetriedOrDiscardedStopCannotBeActedOnAgainAndAnUnknownIdIs404()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        applier.FailAlways(stuck);
        await StopAsync(factory, database);
        var stopId = await OnlyStopIdAsync(database);
        using var client = Admin(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"{StopsUrl()}/{stopId}/retry", null, Ct)).StatusCode);

        var retryAgain = await client.PostAsync($"{StopsUrl()}/{stopId}/retry", null, Ct);
        var discardAfter = await client.PostAsJsonAsync($"{StopsUrl()}/{stopId}/discard", new { reason = "Too late." }, Ct);
        var unknown = await client.PostAsync($"{StopsUrl()}/{Guid.CreateVersion7()}/retry", null, Ct);
        var unknownGet = await client.GetAsync($"{StopsUrl()}/{Guid.CreateVersion7()}", Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, retryAgain.StatusCode);
        Assert.Equal("wms.inventory_event_stop.not_stopped", await CodeOfAsync(retryAgain));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, discardAfter.StatusCode);
        Assert.Equal("wms.inventory_event_stop.not_stopped", await CodeOfAsync(discardAfter));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("wms.inventory_event_stop.not_found", await CodeOfAsync(unknown));
        Assert.Equal(HttpStatusCode.NotFound, unknownGet.StatusCode);
    }

    [Fact]
    public async Task TheListHasStoppedFirstFiltersByStatusAndCountsEveryStatusEvenAtZero()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var first = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        var second = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(1));
        applier.FailAlways(first);
        applier.FailAlways(second);
        await StopAsync(factory, database);
        var firstStop = await ScalarAsync<Guid>(database, "SELECT id FROM wms.inventory_event_stops WHERE message_id = @id", ("id", first));
        using var client = Admin(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"{StopsUrl()}/{firstStop}/retry", null, Ct)).StatusCode);

        var all = await JsonOfAsync(await client.GetAsync(StopsUrl(), Ct));
        var onlyRetried = await JsonOfAsync(await client.GetAsync($"{StopsUrl()}?status=Retried", Ct));
        var invalid = await client.GetAsync($"{StopsUrl()}?status=Parked", Ct);

        Assert.Equal(["Stopped", "Retried"], all.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("status").GetString()));
        Assert.Equal(2, all.GetProperty("totalCount").GetInt32());
        var counts = all.GetProperty("counts");
        Assert.Equal((1, 1, 0), (counts.GetProperty("stopped").GetInt32(), counts.GetProperty("retried").GetInt32(), counts.GetProperty("discarded").GetInt32()));
        Assert.Equal("Retried", Assert.Single(onlyRetried.GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        // Los conteos no dependen del filtro: la pantalla dibuja las pestañas con ellos.
        Assert.Equal(1, onlyRetried.GetProperty("counts").GetProperty("stopped").GetInt32());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(invalid));
    }

    [Fact]
    public async Task TheDetailHasTheDocumentTheEventTheErrorTheLinesAndTheHistory()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var documentId = Guid.CreateVersion7();
        var lineId = Guid.CreateVersion7();
        var stuck = await PublishAsync(database, documentId, 1, Recent(), lineId);
        applier.FailAlways(stuck);
        await StopAsync(factory, database);
        var stopId = await OnlyStopIdAsync(database);
        using var client = Admin(factory);
        await client.PostAsync($"{StopsUrl()}/{stopId}/retry", null, Ct);
        // Sigue fallando: vuelve a detenerse como una detención nueva del mismo mensaje.
        await StopAsync(factory, database);
        var secondStop = await OnlyStopIdAsync(database);

        var detail = await JsonOfAsync(await client.GetAsync($"{StopsUrl()}/{secondStop}", Ct));

        Assert.Equal(secondStop, detail.GetProperty("id").GetGuid());
        Assert.NotEqual(stopId, secondStop);
        Assert.Equal("Stopped", detail.GetProperty("status").GetString());
        Assert.Equal("Order", detail.GetProperty("documentType").GetString());
        Assert.Equal(documentId, detail.GetProperty("documentId").GetGuid());
        Assert.Equal(Created, detail.GetProperty("eventName").GetString());
        Assert.Equal(InventoryRetryCurve.MaxAttempts, detail.GetProperty("attempts").GetInt32());
        Assert.Equal("The applier failed on purpose.", detail.GetProperty("errorMessage").GetString());
        Assert.Equal(lineId, Assert.Single(detail.GetProperty("lines").EnumerateArray()).GetProperty("lineId").GetGuid());
        // La historia son las detenciones del mismo mensaje, la más vieja primero.
        Assert.Equal(
            [stopId, secondStop],
            detail.GetProperty("history").EnumerateArray().Select(entry => entry.GetProperty("id").GetGuid()));
        Assert.Equal("Retried", detail.GetProperty("history")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task TheLinesCarryTheProductNameAndTheResolvedByNameComesFromTheMemberDirectory()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var variantId = await CreateVariantAsync(factory, "KG-P", null, [], "Harina");
        var lineId = Guid.CreateVersion7();
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(), lineId, variantId: variantId);
        applier.FailAlways(stuck);
        await StopAsync(factory, database);
        var stopId = await OnlyStopIdAsync(database);
        using var client = Admin(factory);

        var pending = await JsonOfAsync(await client.GetAsync($"{StopsUrl()}/{stopId}", Ct));
        var line = Assert.Single(pending.GetProperty("lines").EnumerateArray());
        Assert.Equal("Harina", line.GetProperty("productName").GetString());
        Assert.Equal("KG-P", line.GetProperty("variantCode").GetString());
        Assert.False(string.IsNullOrEmpty(line.GetProperty("baseUom").GetString()));
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("resolvedByName").ValueKind);

        // Descartarla la resuelve quien llama: su nombre viaja en el detalle, en la historia, en la lista y en lo no aplicado.
        var discard = await client.PostAsJsonAsync($"{StopsUrl()}/{stopId}/discard", new { reason = "Closed on purpose." }, Ct);
        Assert.Equal(HttpStatusCode.OK, discard.StatusCode);
        var body = await JsonOfAsync(discard);
        var stop = body.GetProperty("stop");
        Assert.Equal("Caller", stop.GetProperty("resolvedByName").GetString());
        Assert.Equal("Caller", Assert.Single(stop.GetProperty("history").EnumerateArray()).GetProperty("resolvedByName").GetString());
        var notApplied = Assert.Single(body.GetProperty("notApplied").GetProperty("lines").EnumerateArray());
        Assert.Equal("Harina", notApplied.GetProperty("productName").GetString());

        var list = await JsonOfAsync(await client.GetAsync($"{StopsUrl()}?status=Discarded", Ct));
        Assert.Equal("Caller", Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("resolvedByName").GetString());
    }

    [Fact]
    public async Task ADeletedVariantTravelsWithAnEmptyNameAndAnUnresolvedStopHasNoResolverName()
    {
        var (database, factory, applier) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(), Guid.CreateVersion7());
        applier.FailAlways(stuck);
        await StopAsync(factory, database);
        var stopId = await OnlyStopIdAsync(database);
        using var client = Admin(factory);

        var detail = await JsonOfAsync(await client.GetAsync($"{StopsUrl()}/{stopId}", Ct));
        var line = Assert.Single(detail.GetProperty("lines").EnumerateArray());
        Assert.Equal(string.Empty, line.GetProperty("productName").GetString());
        Assert.Equal(string.Empty, line.GetProperty("variantCode").GetString());

        var list = await JsonOfAsync(await client.GetAsync(StopsUrl(), Ct));
        Assert.Equal(JsonValueKind.Null, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("resolvedByName").ValueKind);
    }

    [Fact]
    public async Task WithoutThePermissionOrWithTheModuleOffEveryRouteIs403()
    {
        var (database, factory, _) = await OpenAsync();
        await using var _db = database;
        using var _f = factory;
        var stopId = Guid.CreateVersion7();
        using var reader = CreateClient(factory, SubjectId, TenantId, WmsPermissions.DocumentRead, WmsPermissions.TaskManage);

        foreach (var (method, url) in new[]
        {
            (HttpMethod.Get, StopsUrl()),
            (HttpMethod.Get, $"{StopsUrl()}/{stopId}"),
            (HttpMethod.Post, $"{StopsUrl()}/{stopId}/retry"),
            (HttpMethod.Post, $"{StopsUrl()}/{stopId}/discard"),
        })
        {
            using var request = new HttpRequestMessage(method, url);
            if (method == HttpMethod.Post)
            {
                request.Content = JsonContent.Create(new { reason = "x" });
            }

            var response = await reader.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, WmsPermissions.InventoryEventsManage);
        var otherTenant = await outsider.GetAsync(StopsUrl(), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(otherTenant));
    }

    [Fact]
    public async Task WithTheModuleOffTheStoppedEventsAre403()
    {
        var (database, factory, _) = await OpenAsync(TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Wms));
        await using var _db = database;
        using var _f = factory;
        using var client = Admin(factory);

        var response = await client.GetAsync(StopsUrl(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private sealed class Applier : IInventoryEventApplier
    {
        private readonly ConcurrentDictionary<Guid, bool> _failing = [];
        private readonly ConcurrentDictionary<Guid, int> _calls = [];
        private readonly ConcurrentQueue<Guid> _applied = [];

        public IReadOnlyList<Guid> Applied => [.. _applied];

        public void FailAlways(Guid messageId) => _failing[messageId] = true;

        public void Fix(Guid messageId) => _failing.TryRemove(messageId, out _);

        public int Calls(Guid messageId) => _calls.TryGetValue(messageId, out var count) ? count : 0;

        public Task ApplyAsync(InventoryMessage message, CancellationToken cancellationToken)
        {
            _calls.AddOrUpdate(message.MessageId, 1, (_, count) => count + 1);
            if (_failing.ContainsKey(message.MessageId))
            {
                throw new InvalidOperationException("The applier failed on purpose.");
            }

            _applied.Enqueue(message.MessageId);
            return Task.CompletedTask;
        }
    }
}
