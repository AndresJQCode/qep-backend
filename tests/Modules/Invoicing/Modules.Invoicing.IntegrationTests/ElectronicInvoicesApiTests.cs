using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Infrastructure.Batches;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Las rutas neutras de la factura del pedido y de la tanda (spec 2026-12-15 electronic invoices routes), por HTTP contra la base real con el
/// proveedor ficticio. Ningún cuerpo ni nombre de archivo nombra a un proveedor real (CA-4): cada respuesta pasa por
/// <see cref="Setup.SendAsync"/>, que lo afirma. El seed no lleva conexiones del proveedor real.
/// </summary>
public sealed class ElectronicInvoicesApiTests
{
    private const decimal Total = 35_700m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AvailabilityWithoutProviderNamesTheCompany()
    {
        await using var setup = await Setup.CreateAsync(assigned: false);

        var body = await setup.OkAsync(
            HttpMethod.Get, setup.Invoices("/availability"), evidence: "electronic_invoices_availability_without_provider.json");

        Assert.False(body.GetProperty("available").GetBoolean());
        Assert.Equal("invoicing.invoice.no_connection", body.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("queuedBatchId").ValueKind);
        Assert.Equal("Café La Montaña SAS", body.GetProperty("companyName").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("provider").ValueKind);
    }

    [Fact]
    public async Task AvailabilityWithTheFakeProviderNamesIt()
    {
        await using var setup = await Setup.CreateAsync();

        var body = await setup.OkAsync(
            HttpMethod.Get, setup.Invoices("/availability"), evidence: "electronic_invoices_availability_fake_provider.json");

        Assert.True(body.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("reason").ValueKind);
        AssertProvider(body);
    }

    [Fact]
    public async Task PreviewShowsTheFakeProvidersDraft()
    {
        await using var setup = await Setup.CreateAsync();

        var body = await setup.OkAsync(HttpMethod.Get, setup.Invoices("/preview"), evidence: "electronic_invoices_preview.json");

        var draft = Assert.Single(body.GetProperty("drafts").EnumerateArray());
        Assert.Equal(("Order", Total), (draft.GetProperty("kind").GetString(), draft.GetProperty("total").GetDecimal()));
        var payment = Assert.Single(draft.GetProperty("payments").EnumerateArray());
        Assert.Equal("fake-cash", payment.GetProperty("providerPaymentTypeId").GetString());
        Assert.Equal(Total, payment.GetProperty("value").GetDecimal());
        Assert.Empty(body.GetProperty("missing").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("totalsMismatch").ValueKind);
    }

    [Fact]
    public async Task ABatchOfOneIssuesWithTheFakeProvider()
    {
        await using var setup = await Setup.CreateAsync();

        var created = await setup.SendAsync(
            HttpMethod.Post, setup.Batches(), new { orderIds = new[] { setup.Order.OrderId } },
            "electronic_invoices_batch_create.json");
        Assert.Equal(HttpStatusCode.Accepted, created.Status);
        var pending = Assert.Single(created.Body.GetProperty("items").EnumerateArray());
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("provider").ValueKind);

        await setup.DrainAsync();
        var batch = await setup.OkAsync(
            HttpMethod.Get, setup.Batches($"/{created.Body.GetProperty("id").GetGuid()}"),
            evidence: "electronic_invoices_batch_get.json");

        var item = Assert.Single(batch.GetProperty("items").EnumerateArray());
        Assert.Equal(("Invoiced", "FAKE-1"), (item.GetProperty("status").GetString(), item.GetProperty("invoiceNumber").GetString()));
        AssertProvider(item);
        Assert.Empty(item.GetProperty("providerErrors").EnumerateArray());
    }

    [Fact]
    public async Task TheListCarriesTheProviderAndItsTotal()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();

        var body = await setup.OkAsync(HttpMethod.Get, setup.Invoices(), evidence: "electronic_invoices_list.json");

        var row = Assert.Single(body.EnumerateArray());
        Assert.Equal("Created", row.GetProperty("status").GetString());
        Assert.Equal(Total, row.GetProperty("providerTotal").GetDecimal());
        AssertProvider(row);
        Assert.False(row.TryGetProperty("siigoTotal", out _));
    }

    // CA-3: el plazo seguro de reenvío es el del proveedor de la factura (1 h en el ficticio).
    [Fact]
    public async Task PastTheProvidersResendWindowItOffersResolveNotResend()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Provider.Answer = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, MayHaveLeft: true);
        await setup.IssueAsync();
        setup.Time.Shift = TimeSpan.FromMinutes(61);

        var body = await setup.OkAsync(
            HttpMethod.Get, setup.Invoices(), evidence: "electronic_invoices_list_past_resend_window.json");

        var row = Assert.Single(body.EnumerateArray());
        Assert.Equal("Unknown", row.GetProperty("status").GetString());
        Assert.False(row.GetProperty("canResend").GetBoolean());
        Assert.True(row.GetProperty("canResolve").GetBoolean());
        // Unknown ya no está "por confirmar": eso es de una Pending (Invoice.IsAwaitingConfirmation).
        Assert.False(row.GetProperty("awaitingConfirmation").GetBoolean());
    }

    [Fact]
    public async Task ResolvingExistsLeavesItCreated()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Provider.Answer = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, MayHaveLeft: true);
        await setup.IssueAsync();

        var body = await setup.OkAsync(
            HttpMethod.Post, setup.Invoices("/resolve"), new { outcome = "exists", number = "FAKE-77" },
            "electronic_invoices_resolve_exists.json");

        Assert.Equal(("Created", "FAKE-77"), (body.GetProperty("status").GetString(), body.GetProperty("number").GetString()));
        AssertProvider(body);
    }

    [Fact]
    public async Task StampingSendsItToTheTaxAuthority()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();

        var body = await setup.OkAsync(
            HttpMethod.Post, setup.Invoices("/stamp"), evidence: "electronic_invoices_stamp.json");

        Assert.Equal(("Stamped", "fake-tax-id"), (body.GetProperty("status").GetString(), body.GetProperty("cufe").GetString()));
        AssertProvider(body);
    }

    [Fact]
    public async Task ConfirmingTheAnnulmentReleasesTheOrder()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();

        var body = await setup.OkAsync(
            HttpMethod.Post, setup.Invoices("/annulment"), evidence: "electronic_invoices_annulment.json");

        var row = Assert.Single(body.EnumerateArray());
        Assert.Equal(
            ("Annulled", "invoicing.invoice.annulled_by_provider"),
            (row.GetProperty("status").GetString(), row.GetProperty("errorCode").GetString()));
        Assert.Null(await setup.ScalarAsync("SELECT invoice_provider FROM quotations.orders"));
    }

    [Fact]
    public async Task ThePdfComesFromTheFakeProvider()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();
        var id = await setup.InvoiceIdAsync();

        using var response = await setup.Client.GetAsync(setup.Invoices($"/{id}/pdf"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(FakeInvoicingProvider.PdfBytes, await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("FAKE-1.pdf", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        await AssertNeutralAsync(response);
    }

    [Fact]
    public async Task SendingByWhatsAppAnInvoiceWithoutPdfIsNotFound()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Provider.Answer = _ => new InvoiceSendResult.Rejected(InvoiceRejection.Data, "invalid_field", null, null);
        await setup.IssueAsync();
        var id = await setup.InvoiceIdAsync();

        var response = await setup.SendAsync(
            HttpMethod.Post, setup.Invoices($"/{id}/send-whatsapp"), evidence: "electronic_invoices_send_whatsapp_not_found.json");

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal("invoicing.invoice.not_found", response.Body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AnOrderAlreadyInABatchIsAConflict()
    {
        await using var setup = await Setup.CreateAsync();
        var request = new { orderIds = new[] { setup.Order.OrderId } };
        await setup.SendAsync(HttpMethod.Post, setup.Batches(), request);

        var response = await setup.SendAsync(
            HttpMethod.Post, setup.Batches(), request, "electronic_invoices_batch_order_in_progress.json");

        Assert.Equal(HttpStatusCode.Conflict, response.Status);
        Assert.Equal("invoicing.batch.order_in_progress", response.Body.GetProperty("code").GetString());
        Assert.Equal(
            setup.Order.OrderId,
            Assert.Single(response.Body.GetProperty("details").GetProperty("orderIds").EnumerateArray()).GetGuid());
    }

    [Fact]
    public async Task AnUnknownBatchIsNotFound()
    {
        await using var setup = await Setup.CreateAsync();

        var response = await setup.SendAsync(
            HttpMethod.Get, setup.Batches($"/{Guid.CreateVersion7()}"), evidence: "electronic_invoices_batch_not_found.json");

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal("invoicing.batch.not_found", response.Body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ABadPaymentChoiceNamesTheNeutralField()
    {
        await using var setup = await Setup.CreateAsync();

        var response = await setup.SendAsync(
            HttpMethod.Post,
            setup.Batches(),
            new
            {
                orderIds = new[] { setup.Order.OrderId },
                payments = new[] { new { kind = "Order", proofId = Guid.CreateVersion7(), providerPaymentTypeId = "" } },
            },
            "electronic_invoices_batch_validation.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.Status);
        Assert.Equal("validation.failed", response.Body.GetProperty("code").GetString());
        Assert.True(response.Body.GetProperty("errors").TryGetProperty("payments[0].providerPaymentTypeId", out _));
    }

    [Fact]
    public async Task WithoutTheIssuePermissionItIsForbidden()
    {
        await using var setup = await Setup.CreateAsync();

        await AssertForbiddenAsync(setup.World.Client, setup.World.TenantId, setup.Order.OrderId);
    }

    [Fact]
    public async Task AnotherTenantsRouteIsForbidden()
    {
        await using var setup = await Setup.CreateAsync();

        await AssertForbiddenAsync(setup.Client, Guid.CreateVersion7(), setup.Order.OrderId);
    }

    // Las once rutas, con cuerpos que sólo fallarían por autorización: 403, nunca 404.
    private static async Task AssertForbiddenAsync(HttpClient client, Guid tenantId, Guid orderId)
    {
        var invoices = $"/api/v1/tenants/{tenantId}/orders/{orderId}/electronic-invoices";
        var batches = $"/api/v1/tenants/{tenantId}/invoicing/batches";
        var invoiceId = Guid.CreateVersion7();
        (HttpMethod Method, string Path, object? Body)[] calls =
        [
            (HttpMethod.Get, invoices + "/availability", null),
            (HttpMethod.Get, invoices + "/preview", null),
            (HttpMethod.Get, invoices, null),
            (HttpMethod.Get, $"{invoices}/{invoiceId}/pdf", null),
            (HttpMethod.Post, $"{invoices}/{invoiceId}/send-whatsapp", null),
            (HttpMethod.Post, invoices + "/stamp", null),
            (HttpMethod.Post, invoices + "/resolve", new { outcome = "missing" }),
            (HttpMethod.Post, invoices + "/annulment", null),
            (HttpMethod.Post, batches, new { orderIds = new[] { orderId } }),
            (HttpMethod.Get, batches, null),
            (HttpMethod.Get, $"{batches}/{Guid.CreateVersion7()}", null),
        ];

        foreach (var (method, path, body) in calls)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await client.SendAsync(request, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {(int)response.StatusCode}");
            await AssertNeutralAsync(response);
        }
    }

    private static void AssertProvider(JsonElement body)
    {
        var provider = body.GetProperty("provider");
        Assert.Equal(("fake", "Proveedor de pruebas"), (provider.GetProperty("key").GetString(), provider.GetProperty("name").GetString()));
    }

    private static async Task AssertNeutralAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("siigo", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("siigo", response.Content.Headers.ContentDisposition?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>El proveedor ficticio registrado, el café asignado a su conexión (salvo <c>assigned: false</c>), un pedido pagado, el
    /// reloj de la prueba y un cliente con <c>invoicing.invoice.issue</c>.</summary>
    private sealed record Setup(
        InvoicingWorld World, FakeInvoicingProvider Provider, PaidOrder Order, ShiftedTime Time, HttpClient Client) : IAsyncDisposable
    {
        public static async Task<Setup> CreateAsync(bool assigned = true)
        {
            var provider = new FakeInvoicingProvider();
            var time = new ShiftedTime();
            var world = await InvoicingWorld.CreateAsync(withConnections: false, configureServices: services =>
            {
                services.AddSingleton<IInvoicingProvider>(provider);
                services.Replace(ServiceDescriptor.Singleton<IClock>(time));
            });
            if (assigned)
            {
                await world.AssignAsync(world.CafeCompany, provider.ConnectionId, expectedVersion: 0);
            }

            var order = await world.SeedPaidOrderAsync();
            return new Setup(world, provider, order, time, world.ClientWith(InvoicingPermissions.InvoiceIssue));
        }

        public string Invoices(string tail = "") =>
            $"/api/v1/tenants/{World.TenantId}/orders/{Order.OrderId}/electronic-invoices{tail}";

        public string Batches(string tail = "") => $"/api/v1/tenants/{World.TenantId}/invoicing/batches{tail}";

        public async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
            HttpMethod method, string path, object? body = null, string? evidence = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await Client.SendAsync(request, Ct);
            if (evidence is not null)
            {
                await ApiEvidence.WriteAsync(evidence, request, body, response);
            }

            await AssertNeutralAsync(response);
            var text = await response.Content.ReadAsStringAsync(Ct);
            return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
        }

        public async Task<JsonElement> OkAsync(HttpMethod method, string path, object? body = null, string? evidence = null)
        {
            var response = await SendAsync(method, path, body, evidence);
            Assert.True(response.Status == HttpStatusCode.OK, $"{(int)response.Status}: {response.Body}");
            return response.Body;
        }

        /// <summary>Una tanda del pedido por la ruta y una pasada del worker con el reloj de la prueba.</summary>
        public async Task IssueAsync()
        {
            var created = await SendAsync(HttpMethod.Post, Batches(), new { orderIds = new[] { Order.OrderId } });
            Assert.Equal(HttpStatusCode.Accepted, created.Status);
            await DrainAsync();
        }

        public async Task DrainAsync()
        {
            var worker = ActivatorUtilities.CreateInstance<InvoiceBatchWorker>(World.Factory.Services, (TimeProvider)Time);
            await worker.DrainAsync(Ct);
        }

        public async Task<Guid> InvoiceIdAsync() =>
            (await InvoicingApiHarness.ScalarAsync<Guid?>(World.ConnectionString, "SELECT id FROM invoicing.invoices"))!.Value;

        public Task<string?> ScalarAsync(string sql) => InvoicingApiHarness.ScalarAsync<string?>(World.ConnectionString, sql);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await World.DisposeAsync();
        }
    }
}
