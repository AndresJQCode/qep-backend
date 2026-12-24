using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using Modules.Storage.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Las órdenes de compra del cliente por HTTP contra Postgres (tarjeta 664), sobre un proyecto de precio fijo creado desde cotización y
/// con <b>sólo</b> <c>projects.billing.manage</c>. El R2 es el de memoria. Los esperados son los literales de la siembra (Anticipo 4000000,
/// Entrega de Descubrimiento 5000000).</summary>
public sealed class ClientPurchaseOrdersApiTests
{
    private static readonly byte[] PdfBytes = "%PDF-1.7\norden de compra"u8.ToArray();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Opened(
        QepApiFactory Factory, InMemoryObjectStorage Storage, Setup Setup, Guid ProjectId, HttpClient Biller, IAsyncDisposable Database)
        : IAsyncDisposable
    {
        public string Orders => $"{ProjectsUrl()}/{ProjectId}/purchase-orders";

        public async ValueTask DisposeAsync()
        {
            Biller.Dispose();
            Setup.Dispose();
            Factory.Dispose();
            await Database.DisposeAsync();
        }
    }

    private static async Task<Opened> OpenProjectAsync()
    {
        var storage = new InMemoryObjectStorage();
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(storage);
        });
        var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        return new Opened(factory, storage, setup, projectId, CreateBiller(factory, setup), database);
    }

    private static async Task<string> StagingKeyAsync(QepApiFactory factory, Guid fileId)
    {
        await using var connection = new NpgsqlConnection(factory.Services.GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT storage_key FROM storage.file_resources WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", fileId);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    // Abre la subida y hace lo que hace el PUT del navegador; quien crea la orden la completa.
    private static async Task<Guid> UploadAsync(Opened opened)
    {
        using var response = await SendAsync(
            opened.Biller, HttpMethod.Post, $"{opened.Orders}/files",
            new { name = "oc.pdf", mimeType = "application/pdf", sizeBytes = PdfBytes.Length }, "projects_purchase_order_file_opened.json");
        var session = await JsonOfAsync(response, HttpStatusCode.Created);
        var fileId = session.GetProperty("fileId").GetGuid();
        await opened.Storage.UploadAsync(await StagingKeyAsync(opened.Factory, fileId), PdfBytes, "application/pdf", Ct);
        return fileId;
    }

    private static async Task<HttpResponseMessage> PostOrderAsync(
        Opened opened, string number, Guid[]? milestones = null, Guid[]? charges = null, decimal? amount = 9_000_000m,
        string? evidence = null) =>
        await SendAsync(
            opened.Biller, HttpMethod.Post, opened.Orders,
            new
            {
                number,
                issuedOn = "2026-12-01",
                amount,
                milestoneIds = milestones ?? [],
                chargeIds = charges ?? [],
                note = (string?)null,
                fileId = await UploadAsync(opened),
            },
            evidence);

    private static async Task<JsonElement> CreateOrderAsync(
        Opened opened, string number, Guid[]? milestones = null, Guid[]? charges = null)
    {
        using var response = await PostOrderAsync(opened, number, milestones, charges);
        return await JsonOfAsync(response, HttpStatusCode.Created);
    }

    private static async Task<JsonElement> VoidOrderAsync(Opened opened, Guid orderId)
    {
        using var response = await SendAsync(
            opened.Biller, HttpMethod.Post, $"{opened.Orders}/{orderId}/void", new { reason = "La reemplazó la OC-2" },
            "projects_purchase_order_voided.json");
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static string ChargeUrl(Opened opened, Guid chargeId, string suffix) =>
        $"{ProjectsUrl()}/{opened.ProjectId}/charges/{chargeId}/{suffix}";

    private static async Task<HttpResponseMessage> AssignAsync(Opened opened, Guid chargeId, Guid? orderId, long? version = null) =>
        await SendAsync(
            opened.Biller, HttpMethod.Put, ChargeUrl(opened, chargeId, "purchase-order"), new { purchaseOrderId = orderId },
            ifMatch: $"\"{version ?? await VersionAsync(opened, chargeId)}\"");

    private static async Task<JsonElement> ChargeOfAsync(Opened opened, Guid chargeId) =>
        (await GetBillingAsync(opened.Biller, opened.ProjectId)).GetProperty("charges").EnumerateArray()
            .Single(charge => charge.GetProperty("id").GetGuid() == chargeId);

    private static async Task<long> VersionAsync(Opened opened, Guid chargeId) =>
        (await ChargeOfAsync(opened, chargeId)).GetProperty("version").GetInt64();

    private static async Task<HttpResponseMessage> InvoiceAsync(Opened opened, Guid chargeId, string number = "FV-1024") =>
        await SendAsync(
            opened.Biller, HttpMethod.Put, ChargeUrl(opened, chargeId, "invoice"), new { number, issuedOn = "2026-12-20" },
            ifMatch: $"\"{await VersionAsync(opened, chargeId)}\"");

    private static async Task InvoiceOkAsync(Opened opened, Guid chargeId, string number = "FV-1024")
    {
        using var response = await InvoiceAsync(opened, chargeId, number);
        await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task RequirePurchaseOrderAsync(Opened opened)
    {
        using var response = await SendAsync(
            opened.Biller, HttpMethod.Put, $"{BillingUrl(opened.ProjectId)}/settings", new { purchaseOrderRequired = true },
            "projects_purchase_order_required.json", "\"0\"");
        Assert.True((await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("purchaseOrderRequired").GetBoolean());
    }

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static Guid[] Ids(JsonElement order, string property) =>
        [.. order.GetProperty(property).EnumerateArray().Select(value => value.GetGuid())];

    private static string[] ActionsOf(JsonElement charge) =>
        [.. charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!)];

    private static JsonElement Order(JsonElement charge) => charge.GetProperty("purchaseOrder");

    [Fact]
    public async Task AnOrderCoversSeveralChargesAndItsFileIsDownloaded()
    {
        await using var opened = await OpenProjectAsync();
        var advance = await ChargeAsync(opened.Biller, opened.ProjectId, AdvanceMilestone);

        using var response = await PostOrderAsync(
            opened, "OC-2026-311", [DiscoveryDeliveryMilestone], [Id(advance)], evidence: "projects_purchase_order_created.json");
        var order = await JsonOfAsync(response, HttpStatusCode.Created);
        using var downloadResponse = await SendAsync(
            opened.Biller, HttpMethod.Get, $"{opened.Orders}/{Id(order)}/download", evidenceFile: "projects_purchase_order_download.json");
        var download = await JsonOfAsync(downloadResponse, HttpStatusCode.OK);
        using var repeated = await PostOrderAsync(opened, "OC-2", charges: [Id(advance)]);
        using var listResponse = await SendAsync(
            opened.Biller, HttpMethod.Get, opened.Orders, evidenceFile: "projects_purchase_orders_listed.json");
        var list = await JsonOfAsync(listResponse, HttpStatusCode.OK);

        Assert.Equal("OC-2026-311", order.GetProperty("number").GetString());
        Assert.Equal(new[] { AdvanceMilestone, DiscoveryDeliveryMilestone }.Order(), Ids(order, "milestoneIds").Order());
        Assert.Equal([Id(advance)], Ids(order, "chargeIds"));
        Assert.Equal(0m, order.GetProperty("invoiced").GetDecimal());
        Assert.Equal(9_000_000m, order.GetProperty("balance").GetDecimal());
        Assert.Equal("oc.pdf", order.GetProperty("fileName").GetString());
        Assert.StartsWith("https://r2.test/", download.GetProperty("url").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, repeated.StatusCode);
        Assert.Equal("projects.purchase_order.already_covered", (await ProblemOfAsync(repeated)).Code);
        Assert.Equal([Id(order)], list.EnumerateArray().Select(Id));
        Assert.Equal("OC-2026-311", Order(await ChargeOfAsync(opened, Id(advance))).GetProperty("number").GetString());
    }

    [Fact]
    public async Task TheChargeOfACoveredMilestoneTakesItsOrder()
    {
        await using var opened = await OpenProjectAsync();
        var order = await CreateOrderAsync(opened, "OC-2026-311", [DiscoveryDeliveryMilestone]);

        var first = await ChargeAsync(opened.Biller, opened.ProjectId, DiscoveryDeliveryMilestone);
        using var voided = await VoidChargeAsync(opened.Biller, opened.ProjectId, Id(first), Reason, $"\"{first.GetProperty("version").GetInt64()}\"");
        var again = await ChargeAsync(opened.Biller, opened.ProjectId, DiscoveryDeliveryMilestone);

        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        foreach (var charge in new[] { first, again })
        {
            Assert.Equal(Id(order), Id(Order(charge)));
            Assert.Equal("OC-2026-311", Order(charge).GetProperty("number").GetString());
            Assert.False(Order(charge).GetProperty("voided").GetBoolean());
        }
    }

    [Fact]
    public async Task TheRequirementStopsOnlyTheInvoice()
    {
        await using var opened = await OpenProjectAsync();
        var advance = Id(await ChargeAsync(opened.Biller, opened.ProjectId, AdvanceMilestone));
        await InvoiceOkAsync(opened, advance);
        var actionsBefore = ActionsOf(await ChargeOfAsync(opened, advance));

        await RequirePurchaseOrderAsync(opened);
        var actionsAfter = ActionsOf(await ChargeOfAsync(opened, advance));
        using var supportResponse = await SendAsync(opened.Biller, HttpMethod.Post, $"{ProjectsUrl()}/{opened.ProjectId}/support/charge");
        var support = await JsonOfAsync(supportResponse, HttpStatusCode.Created);
        using var rejected = await InvoiceAsync(opened, Id(support), "FV-1025");
        using var paid = await SendAsync(
            opened.Biller, HttpMethod.Put, ChargeUrl(opened, advance, "payment"), new { paidOn = "2026-12-21", note = (string?)null },
            ifMatch: $"\"{await VersionAsync(opened, advance)}\"");

        // El que ya estaba facturado antes de activar la opción conserva sus acciones y se paga.
        Assert.Equal(actionsBefore, actionsAfter);
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        Assert.DoesNotContain("Invoice", ActionsOf(support));
        Assert.DoesNotContain("SetPurchaseOrder", ActionsOf(support));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("projects.charge.purchase_order_required", (await ProblemOfAsync(rejected)).Code);

        var order = await CreateOrderAsync(opened, "OC-1");
        Assert.Equal("SetPurchaseOrder", ActionsOf(await ChargeOfAsync(opened, Id(support)))[^1]);
        using var assigned = await AssignAsync(opened, Id(support), Id(order));
        Assert.Contains("Invoice", ActionsOf(await JsonOfAsync(assigned, HttpStatusCode.OK)));
        await InvoiceOkAsync(opened, Id(support), "FV-1025");
    }

    [Fact]
    public async Task VoidingAnOrderFreesWhatIsNotInvoiced()
    {
        await using var opened = await OpenProjectAsync();
        var advance = Id(await ChargeAsync(opened.Biller, opened.ProjectId, AdvanceMilestone));
        var delivery = Id(await ChargeAsync(opened.Biller, opened.ProjectId, DiscoveryDeliveryMilestone));
        var order = await CreateOrderAsync(opened, "OC-1", charges: [advance, delivery]);
        await InvoiceOkAsync(opened, advance);
        await RequirePurchaseOrderAsync(opened);
        var invoicedVersion = await VersionAsync(opened, advance);
        var confirmedVersion = await VersionAsync(opened, delivery);

        var voided = await VoidOrderAsync(opened, Id(order));
        var freed = await ChargeOfAsync(opened, delivery);
        var kept = await ChargeOfAsync(opened, advance);
        using var download = await SendAsync(opened.Biller, HttpMethod.Get, $"{opened.Orders}/{Id(order)}/download");
        using var rejected = await InvoiceAsync(opened, delivery, "FV-1025");
        using var removed = await SendAsync(
            opened.Biller, HttpMethod.Delete, ChargeUrl(opened, advance, "invoice"), new { reason = "Número mal digitado" },
            ifMatch: $"\"{invoicedVersion}\"");
        using var rejectedAgain = await InvoiceAsync(opened, advance);

        Assert.Equal(JsonValueKind.Null, Order(freed).ValueKind);
        Assert.Equal(confirmedVersion + 1, freed.GetProperty("version").GetInt64());
        Assert.Equal(invoicedVersion, kept.GetProperty("version").GetInt64());
        Assert.True(Order(kept).GetProperty("voided").GetBoolean());
        Assert.Equal("La reemplazó la OC-2", voided.GetProperty("voidReason").GetString());
        Assert.Equal(new[] { advance, delivery }.Order(), Ids(voided, "chargeIds").Order());
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("projects.charge.purchase_order_required", (await ProblemOfAsync(rejected)).Code);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal("projects.charge.purchase_order_required", (await ProblemOfAsync(rejectedAgain)).Code);

        var replacement = await CreateOrderAsync(opened, "OC-2", charges: [advance, delivery]);
        Assert.Equal(2, Ids(replacement, "chargeIds").Length);
        await InvoiceOkAsync(opened, delivery, "FV-1025");
        await InvoiceOkAsync(opened, advance);
    }

    [Fact]
    public async Task MovingTheOrderOfAMilestoneChargeMovesTheMilestone()
    {
        await using var opened = await OpenProjectAsync();
        var advance = Id(await ChargeAsync(opened.Biller, opened.ProjectId, AdvanceMilestone));
        var first = Id(await CreateOrderAsync(opened, "OC-1", [AdvanceMilestone]));
        var second = Id(await CreateOrderAsync(opened, "OC-2"));

        using var moved = await AssignAsync(opened, advance, second);
        var afterMove = await ListAsync(opened);
        using var released = await AssignAsync(opened, advance, null);
        var afterRelease = await ListAsync(opened);

        Assert.Equal(second, Id(Order(await JsonOfAsync(moved, HttpStatusCode.OK))));
        Assert.Empty(Ids(afterMove[first], "milestoneIds"));
        Assert.Equal([AdvanceMilestone], Ids(afterMove[second], "milestoneIds"));
        Assert.Equal(JsonValueKind.Null, Order(await JsonOfAsync(released, HttpStatusCode.OK)).ValueKind);
        Assert.All(afterRelease.Values, order => Assert.Empty(Ids(order, "milestoneIds")));
    }

    private static async Task<Dictionary<Guid, JsonElement>> ListAsync(Opened opened)
    {
        using var response = await SendAsync(opened.Biller, HttpMethod.Get, opened.Orders);
        return (await JsonOfAsync(response, HttpStatusCode.OK)).EnumerateArray().ToDictionary(Id);
    }

    [Fact]
    public async Task WithoutThePermissionOrFromAnotherCompanyItIs403()
    {
        await using var opened = await OpenProjectAsync();
        var advance = Id(await ChargeAsync(opened.Biller, opened.ProjectId, AdvanceMilestone));
        var order = Id(await CreateOrderAsync(opened, "OC-1"));
        await SeedTenantAsync(opened.Factory, OtherTenantId);
        using var reader = CreateClient(opened.Factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        using var outsider = CreateClient(opened.Factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);
        (HttpMethod Method, string Url, object? Body, string? IfMatch)[] routes =
        [
            (HttpMethod.Get, opened.Orders, null, null),
            (HttpMethod.Post, $"{opened.Orders}/files", new { name = "oc.pdf", mimeType = "application/pdf", sizeBytes = 10 }, null),
            (HttpMethod.Post, opened.Orders, new { number = "OC-9", issuedOn = "2026-12-01", fileId = Guid.CreateVersion7() }, null),
            (HttpMethod.Post, $"{opened.Orders}/{order}/void", new { reason = "Error" }, null),
            (HttpMethod.Get, $"{opened.Orders}/{order}/download", null, null),
            (HttpMethod.Put, ChargeUrl(opened, advance, "purchase-order"), new { purchaseOrderId = order }, "\"1\""),
        ];

        foreach (var client in new[] { reader, outsider })
        {
            foreach (var route in routes)
            {
                using var response = await SendAsync(client, route.Method, route.Url, route.Body, ifMatch: route.IfMatch);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{route.Method} {route.Url}: {response.StatusCode}");
            }
        }
    }

    [Fact]
    public async Task TheVersionOfTheChargeIsRequired()
    {
        await using var opened = await OpenProjectAsync();
        var advance = Id(await ChargeAsync(opened.Biller, opened.ProjectId, AdvanceMilestone));
        var order = Id(await CreateOrderAsync(opened, "OC-1"));
        var url = ChargeUrl(opened, advance, "purchase-order");

        using var without = await SendAsync(opened.Biller, HttpMethod.Put, url, new { purchaseOrderId = order });
        using var stale = await AssignAsync(opened, advance, order, version: 99);
        // Una orden que sí existe, pero en otro proyecto de la empresa: la misma respuesta que una que no existe.
        var elsewhere = opened with { ProjectId = await InsertBlankProjectAsync(opened.Factory, Guid.CreateVersion7()) };
        var foreign = Id(await CreateOrderAsync(elsewhere, "OC-9"));
        using var ofAnotherProject = await AssignAsync(opened, advance, foreign);

        Assert.Equal(HttpStatusCode.PreconditionRequired, without.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ofAnotherProject.StatusCode);
        Assert.Equal("projects.purchase_order.not_found", (await ProblemOfAsync(ofAnotherProject)).Code);
    }
}
