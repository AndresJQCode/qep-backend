using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;
using static Modules.Projects.IntegrationTests.ProjectsWorkerTestSupport;
using QuotationBillingMode = Modules.Quotations.Domain.ProjectBillingMode;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-25 (tarjeta 802), paso 12: la entrega de una fase por HTTP contra Postgres, y sus carreras. Los esperados son los
/// literales de la siembra de cobro fijo (<see cref="ProjectsQuotationSeed.ApproveWithBillingAsync"/>): «Entrega de Descubrimiento», base
/// 5.000.000 e IVA 950.000.</summary>
public sealed class ProjectEpicDeliveryApiTests
{
    private const string DueEvent = "projects.milestone.due.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Un día pasado fijo: «hoy» es el real de la empresa, así que cualquier corrida lo admite.
    private static readonly object Acceptance = new { acceptedOn = "2026-01-15", acceptedByName = "Marta Ruiz", note = "Acta firmada" };

    private sealed record Opened(
        QepApiFactory Factory, Setup Setup, Guid ProjectId, Guid DiscoveryEpicId, HttpClient Lina, HttpClient Biller,
        IAsyncDisposable Database)
        : IAsyncDisposable
    {
        public string Board => $"{ProjectsUrl()}/{ProjectId}";

        public string DeliveryUrl => $"{Board}/epics/{DiscoveryEpicId}/delivery";

        public async ValueTask DisposeAsync()
        {
            Lina.Dispose();
            Biller.Dispose();
            Setup.Dispose();
            Factory.Dispose();
            await Database.DisposeAsync();
        }
    }

    // Un proyecto de cobro fijo con «Descubrimiento» y «App móvil»; el tablero queda en la versión 1.
    private static async Task<Opened> OpenProjectAsync()
    {
        var (database, factory) = await ProjectsApiHarness.OpenAsync();
        var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        var lina = CreateManagerMemberClient(factory, setup.Members.Lead);
        var board = await GetBoardAsync(lina, $"{ProjectsUrl()}/{projectId}");
        var discovery = EpicOfPhase(board, DiscoveryPhase).GetProperty("id").GetGuid();
        return new Opened(factory, setup, projectId, discovery, lina, CreateBiller(factory, setup), database);
    }

    // Por SQL: deja las historias hechas sin mover la versión del proyecto, que es la que las pruebas mandan en If-Match.
    private static Task<int> FinishStoriesAsync(QepApiFactory factory, Guid projectId) =>
        ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET \"column\" = 'Done' WHERE project_id = '{projectId}'");

    private static async Task<JsonElement> GetBoardAsync(HttpClient client, string url)
    {
        using var response = await SendAsync(client, HttpMethod.Get, url);
        return await OpenedBoard.JsonOfAsync(response);
    }

    private static JsonElement EpicOfPhase(JsonElement board, Guid phaseId) =>
        board.GetProperty("epics").EnumerateArray().Single(epic =>
            epic.GetProperty("sourcePhaseId").ValueKind == JsonValueKind.String && epic.GetProperty("sourcePhaseId").GetGuid() == phaseId);

    private static List<string?> ActionsOf(JsonElement epic) =>
        [.. epic.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString())];

    private static Task<HttpResponseMessage> DeliverAsync(Opened opened, long version) =>
        SendAsync(opened.Lina, HttpMethod.Post, opened.DeliveryUrl, Acceptance, ifMatch: $"\"{version}\"");

    private static async Task<JsonElement> DeliveredAsync(Opened opened, long version)
    {
        using var response = await DeliverAsync(opened, version);
        return await OpenedBoard.JsonOfAsync(response);
    }

    private static Task<HttpResponseMessage> RevertAsync(Opened opened, long version) =>
        SendAsync(opened.Lina, HttpMethod.Delete, opened.DeliveryUrl, ifMatch: $"\"{version}\"");

    private static async Task<List<JsonElement>> ChargesAsync(Opened opened) =>
        [.. (await GetBillingAsync(opened.Biller, opened.ProjectId)).GetProperty("charges").EnumerateArray()];

    [Fact]
    public async Task DeliveringAPhaseChargesItsMilestoneAndNotifies()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened.Factory, opened.ProjectId);

        var board = await DeliveredAsync(opened, 1);

        Assert.Equal(2, board.GetProperty("version").GetInt64());
        var discovery = EpicOfPhase(board, DiscoveryPhase);
        var delivery = discovery.GetProperty("delivery");
        Assert.Equal(
            ["acceptedByName", "acceptedOn", "note", "recordedByName"],
            delivery.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("2026-01-15", delivery.GetProperty("acceptedOn").GetString());
        Assert.Equal("Marta Ruiz", delivery.GetProperty("acceptedByName").GetString());
        Assert.Equal("Acta firmada", delivery.GetProperty("note").GetString());
        Assert.Equal("Lina Líder", delivery.GetProperty("recordedByName").GetString());
        // Con el cobro vivo no se ofrece revertir; la otra fase, con todo hecho, sí se puede entregar.
        Assert.Empty(ActionsOf(discovery));
        Assert.Equal(["RecordDelivery"], ActionsOf(EpicOfPhase(board, MobilePhase)));
        Assert.Equal(board.GetRawText(), (await GetBoardAsync(opened.Lina, opened.Board)).GetRawText());

        var charge = Assert.Single(await ChargesAsync(opened));
        Assert.Equal(1, charge.GetProperty("number").GetInt64());
        Assert.Equal("Milestone", charge.GetProperty("kind").GetString());
        Assert.Equal("Confirmed", charge.GetProperty("status").GetString());
        Assert.Equal(DiscoveryDeliveryMilestone, charge.GetProperty("milestoneId").GetGuid());
        Assert.Equal("Entrega de Descubrimiento", charge.GetProperty("concept").GetString());
        Assert.Equal(5000000m, charge.GetProperty("base").GetDecimal());
        Assert.Equal(950000m, charge.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(5950000m, charge.GetProperty("total").GetDecimal());
        Assert.Equal("Lina Líder", charge.GetProperty("createdByName").GetString());

        var chargeId = charge.GetProperty("id").GetGuid();
        var notice = Assert.Single(await OutboxPayloadsAsync(opened.Factory, DueEvent));
        Assert.Equal(chargeId, notice.GetProperty("chargeId").GetGuid());
        Assert.Equal(DiscoveryDeliveryMilestone, notice.GetProperty("milestoneId").GetGuid());
        Assert.Equal("2026-01-15", notice.GetProperty("dueOn").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(opened.Factory, "projects.charge.created", chargeId.ToString()));
        Assert.Equal(
            1, await CountAuditEntriesAsync(opened.Factory, "projects.epic.delivery_recorded", opened.DiscoveryEpicId.ToString()));
    }

    // Spec 2026-12-27 (tarjeta 859): el diálogo «Registrar entrega» nombra lo que quedará cobrable, sin projects.billing.manage (Lina no lo
    // tiene).
    [Fact]
    public async Task TheBoardNamesTheMilestoneThatTheDeliveryCharges()
    {
        await using var opened = await OpenProjectAsync();
        using var walter = CreateWorkerClient(opened.Factory, opened.Setup.Members.Worker);
        static List<string?> NamedOf(JsonElement board, Guid phaseId) =>
            [.. EpicOfPhase(board, phaseId).GetProperty("deliveryMilestones").EnumerateArray().Select(name => name.GetString())];

        var open = await GetBoardAsync(opened.Lina, opened.Board);
        Assert.Empty(NamedOf(open, DiscoveryPhase));
        Assert.Empty(NamedOf(open, MobilePhase));

        await FinishStoriesAsync(opened.Factory, opened.ProjectId);
        var ready = await GetBoardAsync(opened.Lina, opened.Board);
        var named = NamedOf(ready, DiscoveryPhase);
        Assert.Equal(["Entrega de Descubrimiento"], named);
        Assert.Equal(["App móvil"], NamedOf(ready, MobilePhase));
        var worker = await GetBoardAsync(walter, opened.Board);
        Assert.Empty(NamedOf(worker, DiscoveryPhase));
        Assert.Empty(NamedOf(worker, MobilePhase));

        var delivered = await DeliveredAsync(opened, 1);

        Assert.Empty(NamedOf(delivered, DiscoveryPhase));
        Assert.Equal(["App móvil"], NamedOf(delivered, MobilePhase));
        var charge = Assert.Single(await ChargesAsync(opened));
        Assert.Equal(Assert.Single(named), charge.GetProperty("concept").GetString());
    }

    [Fact]
    public async Task TheChargeIsBornWithItsPreInvoiceAndItsPurchaseOrder()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened.Factory, opened.ProjectId);
        await ProjectPreInvoicesApiTests.EnableAsync(opened.Biller, opened.ProjectId);
        // La orden se escribe por el repositorio: subir su archivo lo cubre ClientPurchaseOrdersApiTests.
        var order = ClientPurchaseOrder.Create(
            Guid.Parse(TenantId), opened.ProjectId,
            new ClientPurchaseOrderData(
                "OC-2026-311", new DateOnly(2026, 1, 10), null, "USD", null, Guid.CreateVersion7(), "oc.pdf", [DiscoveryDeliveryMilestone]),
            DateTimeOffset.UtcNow);
        await using (var scope = opened.Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>().Add(order);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await DeliveredAsync(opened, 1);

        var charge = Assert.Single(await ChargesAsync(opened));
        Assert.Equal(1, charge.GetProperty("preInvoice").GetProperty("number").GetInt64());
        Assert.Equal("Generated", charge.GetProperty("preInvoice").GetProperty("status").GetString());
        Assert.Equal("OC-2026-311", charge.GetProperty("purchaseOrder").GetProperty("number").GetString());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(opened.Factory, "projects.pre_invoice.generated"));
    }

    [Fact]
    public async Task TwoDeliveriesAtOnceLeaveOneCharge()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened.Factory, opened.ProjectId);

        var responses = await Task.WhenAll(DeliverAsync(opened, 1), DeliverAsync(opened, 1));
        using var one = responses[0];
        using var two = responses[1];

        // La que pierde es 412 (la versión), o 409 si alcanzó a leer la épica ya entregada.
        var loser = responses.SingleOrDefault(response => response.StatusCode != HttpStatusCode.OK);
        Assert.True(
            loser is { StatusCode: HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict },
            await DescribeRaceAsync(opened.Factory, responses));
        Assert.Equal(
            loser.StatusCode == HttpStatusCode.Conflict ? "projects.epic.already_delivered" : "concurrency.conflict",
            (await ProblemOfAsync(loser)).Code);
        Assert.Single(await ChargesAsync(opened));
        Assert.Single(await OutboxPayloadsAsync(opened.Factory, DueEvent));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(opened.Factory, "projects.charge.created"));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(opened.Factory, "projects.epic.delivery_recorded"));
    }

    [Fact]
    public async Task DeliveringAndMarkingByHandAtOnceLeaveOneCharge()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened.Factory, opened.ProjectId);
        // Marcar otro hito a mano crea la fila del contador de la empresa: es la que la prueba retiene.
        await ChargeAsync(opened.Biller, opened.ProjectId, AdvanceMilestone);

        var connectionString = opened.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync(Ct);
        await using var holding = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand(
            "SELECT 1 FROM projects.project_charge_number_counters WHERE tenant_id = @tenant FOR UPDATE", holder, holding))
        {
            hold.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var delivering = DeliverAsync(opened, 1);
        var marking = SendAsync(opened.Biller, HttpMethod.Post, MilestoneChargeUrl(opened.ProjectId, DiscoveryDeliveryMilestone));
        await WaitUntilBothWaitForTheCounterAsync(connectionString, delivering, marking);
        await holding.CommitAsync(Ct);
        using var delivered = await delivering;
        using var marked = await marking;

        Assert.True(delivered.StatusCode == HttpStatusCode.OK, await DescribeRaceAsync(opened.Factory, delivered, marked));
        Assert.True(
            marked.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict,
            await DescribeRaceAsync(opened.Factory, delivered, marked));
        var handLost = marked.StatusCode == HttpStatusCode.Conflict;
        if (handLost)
        {
            Assert.Equal("projects.charge.milestone_already_charged", (await ProblemOfAsync(marked)).Code);
        }

        var charges = await ChargesAsync(opened);
        Assert.Equal([2L, 1L], charges.Select(charge => charge.GetProperty("number").GetInt64()));
        Assert.Equal(DiscoveryDeliveryMilestone, charges[0].GetProperty("milestoneId").GetGuid());
        // El aviso sólo sale si el cobro lo creó la entrega.
        Assert.Equal(handLost ? 1 : 0, (await OutboxPayloadsAsync(opened.Factory, DueEvent)).Count);
    }

    // Sin esta espera una petición podría terminar antes de que la otra lea, y la prueba pasaría sin candado.
    private static async Task WaitUntilBothWaitForTheCounterAsync(string connectionString, params Task<HttpResponseMessage>[] requests)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var early = requests.FirstOrDefault(request => request.IsCompleted);
            if (early is not null)
            {
                var response = await early;
                Assert.Fail($"A request answered before waiting for the counter: {(int)response.StatusCode} {await BodyAsync(response)}");
            }

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(Ct);
            await using var count = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' " +
                "AND query LIKE '%projects.project_charge_number_counters%'",
                connection);
            if ((long)(await count.ExecuteScalarAsync(Ct))! == requests.Length)
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "The two requests never both waited for the number counter.");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task ALiveChargeBlocksTheRevertUntilItIsVoided()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened.Factory, opened.ProjectId);
        await DeliveredAsync(opened, 1);
        var chargeId = Assert.Single(await ChargesAsync(opened)).GetProperty("id").GetGuid();

        using var blocked = await RevertAsync(opened, 2);

        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("projects.epic.delivery_charged", (await ProblemOfAsync(blocked)).Code);
        var untouched = await GetBoardAsync(opened.Lina, opened.Board);
        Assert.Equal(2, untouched.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Object, EpicOfPhase(untouched, DiscoveryPhase).GetProperty("delivery").ValueKind);
        var kept = Assert.Single(await ChargesAsync(opened));
        Assert.Equal("Confirmed", kept.GetProperty("status").GetString());
        Assert.Equal(1, kept.GetProperty("version").GetInt64());

        using var voided = await VoidChargeAsync(opened.Biller, opened.ProjectId, chargeId, Reason, "\"1\"");
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        using var reverted = await RevertAsync(opened, 2);

        var board = await OpenedBoard.JsonOfAsync(reverted);
        Assert.Equal(3, board.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, EpicOfPhase(board, DiscoveryPhase).GetProperty("delivery").ValueKind);
        Assert.Equal(["RecordDelivery"], ActionsOf(EpicOfPhase(board, DiscoveryPhase)));
        Assert.Equal(
            1, await CountAuditEntriesAsync(opened.Factory, "projects.epic.delivery_reverted", opened.DiscoveryEpicId.ToString()));

        // Entregar de nuevo vuelve a cobrar el hito cuyo cobro se anuló.
        await DeliveredAsync(opened, 3);
        var charges = await ChargesAsync(opened);
        Assert.Equal(["Confirmed", "Voided"], charges.Select(charge => charge.GetProperty("status").GetString()));
    }

    // Spec 2026-12-27 (tarjeta 832): el recorrido de las dos reglas sobre «Mapa de procesos», historia cotizada de «Descubrimiento».
    [Fact]
    public async Task AQuotedStoryMovedOutHoldsTheDeliveryAndReturnsAfterIt()
    {
        await using var opened = await OpenProjectAsync();
        using var walter = CreateWorkerClient(opened.Factory, opened.Setup.Members.Worker);
        static JsonElement MapOf(JsonElement board) => board.GetProperty("stories").EnumerateArray()
            .Single(story => story.GetProperty("title").GetString() == "Mapa de procesos");
        static List<Guid> OpenOf(JsonElement board) =>
            [.. EpicOfPhase(board, DiscoveryPhase).GetProperty("deliveryOpenStoryIds").EnumerateArray().Select(id => id.GetGuid())];
        var map = MapOf(await GetBoardAsync(opened.Lina, opened.Board));
        var mapId = map.GetProperty("id").GetGuid();
        var mapKey = map.GetProperty("key").GetString()!;
        Task<HttpResponseMessage> PutMapAsync(Guid? epicId, long version) => SendAsync(
            walter,
            HttpMethod.Put,
            $"{opened.Board}/stories/{mapId}",
            new
            {
                title = "Mapa de procesos",
                description = (string?)null,
                assigneeMemberId = (Guid?)null,
                epicId,
                dueDate = (string?)null,
                criteria = Array.Empty<object>(),
            },
            ifMatch: $"\"{version}\"");

        using var movedOut = await PutMapAsync(null, 1);
        Assert.Equal(HttpStatusCode.OK, movedOut.StatusCode);
        var held = await GetBoardAsync(opened.Lina, opened.Board);
        Assert.Equal(JsonValueKind.Null, MapOf(held).GetProperty("epicId").ValueKind);
        Assert.Contains(mapId, OpenOf(held));

        using var rejected = await DeliverAsync(opened, 2);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("projects.epic.stories_open", (await ProblemOfAsync(rejected)).Code);
        using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(Ct));
        Assert.Contains(mapKey, problem.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Empty(await ChargesAsync(opened));

        await FinishStoriesAsync(opened.Factory, opened.ProjectId);
        var delivered = await DeliveredAsync(opened, 2);
        Assert.Empty(OpenOf(delivered));
        Assert.Single(await ChargesAsync(opened));

        using var returned = await PutMapAsync(opened.DiscoveryEpicId, 3);
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        var board = await GetBoardAsync(opened.Lina, opened.Board);
        Assert.Equal(opened.DiscoveryEpicId, MapOf(board).GetProperty("epicId").GetGuid());
        Assert.Equal(JsonValueKind.Object, EpicOfPhase(board, DiscoveryPhase).GetProperty("delivery").ValueKind);
        Assert.Single(await ChargesAsync(opened));
    }

    [Fact]
    public async Task AStoryIntoADeliveredEpicOfABlankProjectIs422OnEpicId()
    {
        var (database, factory) = await ProjectsApiHarness.OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var serviceTypeId = await SeedRoleAndServiceTypeAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Lead.MembershipId);
        using var lina = CreateManagerMemberClient(factory, members.Lead);
        using var walter = CreateWorkerClient(factory, members.Worker);
        var boardUrl = $"{ProjectsUrl()}/{projectId}";
        var storiesUrl = $"{boardUrl}/stories";
        using var createdEpic = await SendAsync(lina, HttpMethod.Post, $"{boardUrl}/epics", new { name = "Soporte" }, ifMatch: "\"1\"");
        var epicId = (await OpenedBoard.JsonOfAsync(createdEpic, HttpStatusCode.Created))
            .GetProperty("epics")[0].GetProperty("id").GetGuid();
        using var inside = await SendAsync(
            lina, HttpMethod.Post, storiesUrl, new { title = "Migrar los datos", epicId, serviceTypeId }, ifMatch: "\"2\"");
        await OpenedBoard.JsonOfAsync(inside, HttpStatusCode.Created);
        using var loose = await SendAsync(
            lina, HttpMethod.Post, storiesUrl, new { title = "Capacitar al equipo", serviceTypeId }, ifMatch: "\"3\"");
        var looseId = (await OpenedBoard.JsonOfAsync(loose, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await FinishStoriesAsync(factory, projectId);
        using var delivered = await SendAsync(
            lina, HttpMethod.Post, $"{boardUrl}/epics/{epicId}/delivery", Acceptance, ifMatch: "\"4\"");
        await OpenedBoard.JsonOfAsync(delivered);

        using var created = await SendAsync(
            lina, HttpMethod.Post, storiesUrl, new { title = "Otra historia", epicId, serviceTypeId }, ifMatch: "\"5\"");
        using var moved = await SendAsync(
            walter,
            HttpMethod.Put,
            $"{storiesUrl}/{looseId}",
            new
            {
                title = "Capacitar al equipo",
                description = (string?)null,
                assigneeMemberId = (Guid?)null,
                epicId,
                dueDate = (string?)null,
                criteria = Array.Empty<object>(),
            },
            ifMatch: "\"5\"");

        foreach (var response in new[] { created, moved })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("projects.epic.already_delivered", code);
            Assert.Equal(["epicId"], errors.Keys);
        }

        var board = await GetBoardAsync(lina, boardUrl);
        Assert.Equal(5, board.GetProperty("version").GetInt64());
        Assert.Equal(2, board.GetProperty("stories").GetArrayLength());
    }

    [Fact]
    public async Task TheHeadersAndTheBodyAreChecked()
    {
        await using var opened = await OpenProjectAsync();

        using var open = await DeliverAsync(opened, 1);
        await FinishStoriesAsync(opened.Factory, opened.ProjectId);
        using var withoutHeader = await SendAsync(opened.Lina, HttpMethod.Post, opened.DeliveryUrl, Acceptance);
        using var revertWithoutHeader = await SendAsync(opened.Lina, HttpMethod.Delete, opened.DeliveryUrl);
        using var stale = await DeliverAsync(opened, 9);
        using var empty = await SendAsync(opened.Lina, HttpMethod.Post, opened.DeliveryUrl, new { }, ifMatch: "\"1\"");
        using var tooLong = await SendAsync(
            opened.Lina, HttpMethod.Post, opened.DeliveryUrl,
            new { acceptedOn = "2026-01-15", acceptedByName = new string('a', 201), note = new string('a', 2001) }, ifMatch: "\"1\"");
        using var future = await SendAsync(
            opened.Lina, HttpMethod.Post, opened.DeliveryUrl, new { acceptedOn = "2099-01-01", acceptedByName = "Marta Ruiz" },
            ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, open.StatusCode);
        Assert.Equal("projects.epic.stories_open", (await ProblemOfAsync(open)).Code);
        foreach (var response in new[] { withoutHeader, revertWithoutHeader })
        {
            Assert.Equal((HttpStatusCode)428, response.StatusCode);
            Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(response)).Code);
        }

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        foreach (var (response, fields) in new[]
                 {
                     (empty, new[] { "acceptedByName", "acceptedOn" }),
                     (tooLong, ["acceptedByName", "note"]),
                     (future, ["acceptedOn"]),
                 })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.Equal(fields, errors.Keys.Order(StringComparer.Ordinal));
        }

        Assert.Equal(1, (await GetBoardAsync(opened.Lina, opened.Board)).GetProperty("version").GetInt64());
        Assert.Empty(await ChargesAsync(opened));
    }
}
