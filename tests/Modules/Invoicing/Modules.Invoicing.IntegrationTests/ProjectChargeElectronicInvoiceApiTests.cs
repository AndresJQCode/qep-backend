using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Siigo.IntegrationTests;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>Spec 2026-12-23 (tarjeta 677): emitir, resolver y anular la factura electrónica de un cobro de proyecto, contra Postgres y con
/// Siigo simulado. Las cifras son las de la mesa 16, hechas a mano.</summary>
public sealed class ProjectChargeElectronicInvoiceApiTests
{
    private const string CustomersPath = "/v1/customers";
    private const string InvoicesPath = "/v1/invoices";

    private static readonly TimeSpan LockWindow = TimeSpan.FromSeconds(20);

    private static readonly string[] Both = [InvoicingPermissions.InvoiceIssue, ProjectsPermissions.BillingManage];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Charged(InvoicingWorld World, FakeSiigoApi Siigo, ProjectChargeSeed Seed, HttpClient Client) : IAsyncDisposable
    {
        private string Project => $"/api/v1/tenants/{World.TenantId}/projects/{Seed.ProjectId}";

        public string Invoice(string tail = "") => $"{Project}/charges/{Seed.ChargeId}/electronic-invoice{tail}";

        public string Manual => $"{Project}/charges/{Seed.ChargeId}/invoice";

        public string Payment => $"{Project}/charges/{Seed.ChargeId}/payment";

        public string PreInvoice(string tail = "") => $"{Project}/charges/{Seed.ChargeId}/pre-invoice{tail}";

        public Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
            HttpMethod method, string path, object? body = null, long? version = null) =>
            SendWithAsync(Client, method, path, body, version);

        public async Task<JsonElement> OkAsync(HttpMethod method, string path, object? body = null)
        {
            var (status, answer) = await SendAsync(method, path, body);
            Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {answer}");
            return answer;
        }

        public Task<JsonElement> IssueAsync() => OkAsync(HttpMethod.Post, Invoice("/issue"));

        public async Task<JsonElement> ChargeAsync() =>
            (await OkAsync(HttpMethod.Get, $"{Project}/billing")).GetProperty("charges")[0];

        public async Task<long> VersionAsync() => (await ChargeAsync()).GetProperty("version").GetInt64();

        public Task<(HttpStatusCode Status, JsonElement Body)> VoidAsync(long version) =>
            SendAsync(HttpMethod.Post, $"{Project}/charges/{Seed.ChargeId}/void", new { reason = "Se cobró dos veces." }, version);

        public FakeSiigoCall[] InvoiceCalls() =>
            [.. Siigo.Calls.Where(call => call.Path == InvoicesPath && call.Method == HttpMethod.Post)];

        public Task<long> InvoiceRowsAsync() =>
            InvoicingApiHarness.ScalarAsync<long>(World.ConnectionString, "SELECT count(*) FROM invoicing.invoices");

        public Task<string> SourceAsync() => InvoicingApiHarness.ScalarAsync<string>(
            World.ConnectionString,
            "SELECT concat_ws('|', status, coalesce(invoice_source, ''), coalesce(invoice_number, '')) "
            + "FROM projects.project_charges WHERE id = @id",
            ("id", Seed.ChargeId));

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await World.DisposeAsync();
        }
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendWithAsync(
        HttpClient client, HttpMethod method, string path, object? body = null, long? version = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (version is { } expected)
        {
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{expected}\"");
        }

        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var json = response.Content.Headers.ContentType?.MediaType is { } type && type.Contains("json", StringComparison.Ordinal);
        return (response.StatusCode, json && text.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(text) : default);
    }

    private static async Task<Charged> ArrangeAsync(ProjectChargeSeedOptions? options = null)
    {
        var siigo = new FakeSiigoApi();
        var world = await InvoicingWorld.CreateAsync(
            configureServices: services => InvoicingWorld.UseSimulatedSiigo(services, siigo));
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        var seed = await world.SeedProjectChargeAsync(options);
        await world.ConfigureSiigoForChargeAsync(seed);
        siigo.OnRequest(CustomersPath, InvoicingWorld.AnswerSiigoCustomers);
        siigo.On(
            InvoicesPath, HttpStatusCode.Created,
            $$$"""{"id":"{{{InvoicingWorld.SiigoInvoiceId}}}","name":"FV-1-123","total":1594266.67}""");
        siigo.On(
            $"{InvoicesPath}/{InvoicingWorld.SiigoInvoiceId}/pdf", HttpStatusCode.OK, """{"base64":"JVBERi0xLjQ="}""");
        siigo.On(
            $"{InvoicesPath}/{InvoicingWorld.SiigoInvoiceId}", HttpStatusCode.OK,
            $$$"""{"id":"{{{InvoicingWorld.SiigoInvoiceId}}}","annulled":true,"stamp":{"status":"Draft"}}""");
        return new Charged(world, siigo, seed, world.ClientWith(Both));
    }

    private static void Unanswered(FakeSiigoApi siigo) =>
        siigo.On(InvoicesPath, HttpStatusCode.ServiceUnavailable, "{}");

    private static string Text(JsonElement element, string property) => element.GetProperty(property).GetString()!;

    private static string CodeOf(JsonElement problem) => Text(problem, "code");

    private static string[] ActionsOf(JsonElement charge) =>
        [.. charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!)];

    [Fact]
    public async Task IssuingCreatesTheInvoiceOfThePreview()
    {
        await using var charged = await ArrangeAsync();
        var preview = await charged.OkAsync(HttpMethod.Get, charged.Invoice("/preview"));
        // Ver no escribe en Siigo ni busca al cliente; emitir sí lo busca o lo crea antes de mandar la factura.
        Assert.DoesNotContain(charged.Siigo.Calls, call => call.Path.StartsWith(CustomersPath, StringComparison.Ordinal));

        var invoice = await charged.IssueAsync();

        Assert.Contains(charged.Siigo.Calls, call => call.Path.StartsWith(CustomersPath, StringComparison.Ordinal));
        Assert.Equal(("ProjectCharge", "Created", "FV-1-123"), (Text(invoice, "kind"), Text(invoice, "status"), Text(invoice, "number")));
        Assert.False(invoice.GetProperty("orderMarkFailed").GetBoolean());
        using var sent = JsonDocument.Parse(Assert.Single(charged.InvoiceCalls()).Body!);
        Assert.Equal(
            1_594_266.67m,
            sent.RootElement.GetProperty("payments").EnumerateArray().Sum(payment => payment.GetProperty("value").GetDecimal()));
        Assert.Equal(
            preview.GetProperty("draft").GetProperty("lines").EnumerateArray().Select(line => Text(line, "description")),
            sent.RootElement.GetProperty("items").EnumerateArray().Select(item => Text(item, "description")));
        Assert.Equal("Invoiced|Electronic|FV-1-123", await charged.SourceAsync());
        var stored = (await charged.OkAsync(HttpMethod.Get, charged.Invoice())).GetProperty("invoice");
        Assert.Equal((Text(invoice, "id"), "FV-1-123"), (Text(stored, "id"), Text(stored, "number")));
        Assert.Equal(["MarkPaid"], ActionsOf(await charged.ChargeAsync()));
    }

    [Fact]
    public async Task TwoClicksCreateOneInvoice()
    {
        await using var charged = await ArrangeAsync();
        charged.Siigo.OnRequest(InvoicesPath, _ =>
        {
            Thread.Sleep(1500);
            return FakeSiigoApi.Respond(
                HttpStatusCode.Created,
                $$$"""{"id":"{{{InvoicingWorld.SiigoInvoiceId}}}","name":"FV-1-123","total":1594266.67}""");
        });

        var answers = await Task.WhenAll(charged.IssueAsync(), charged.IssueAsync());

        Assert.All(answers, answer => Assert.True(Text(answer, "status") is "Pending" or "Created", Text(answer, "status")));
        Assert.Equal(Text(answers[0], "id"), Text(answers[1], "id"));
        Assert.Single(charged.InvoiceCalls());
        Assert.Equal(1, await charged.InvoiceRowsAsync());
        Assert.Equal("Invoiced|Electronic|FV-1-123", await charged.SourceAsync());
    }

    // Las dos mitades de la carrera, sin azar: la emisión se detiene con el candado del cobro tomado (mirando al cliente en Siigo), anular o
    // escribir la factura a mano tiene que hacer fila, y la factura no sale hasta que ese otro contestó.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VoidingOrWritingByHandDuringAnIssueWaitsAndSeesTheOpenInvoice(bool byHand)
    {
        using var preparing = new ManualResetEventSlim(false);
        using var prepare = new ManualResetEventSlim(false);
        using var send = new ManualResetEventSlim(false);
        await using var charged = await ArrangeAsync();
        charged.Siigo.OnRequest(CustomersPath, call =>
        {
            preparing.Set();
            prepare.Wait(LockWindow);
            return InvoicingWorld.AnswerSiigoCustomers(call);
        });
        charged.Siigo.OnRequest(InvoicesPath, _ =>
        {
            send.Wait(LockWindow);
            return FakeSiigoApi.Respond(
                HttpStatusCode.Created,
                $$$"""{"id":"{{{InvoicingWorld.SiigoInvoiceId}}}","name":"FV-1-123","total":1594266.67}""");
        });
        var version = await charged.VersionAsync();

        var issue = Task.Run(() => charged.SendAsync(HttpMethod.Post, charged.Invoice("/issue")), Ct);
        Assert.True(await Task.Run(() => preparing.Wait(LockWindow, Ct), Ct), "The issue never reached Siigo.");
        var other = byHand
            ? charged.SendAsync(HttpMethod.Put, charged.Manual, new { number = "FV-9", issuedOn = "2026-12-20" }, version)
            : charged.VoidAsync(version);
        var key = ProjectChargeInvoiceLock.KeyFor(charged.World.TenantId, charged.Seed.ChargeId);
        var waited = Stopwatch.StartNew();
        while (await charged.World.UngrantedAdvisoryLocksAsync(key) == 0)
        {
            Assert.False(other.IsCompleted, "The other request did not wait for the issue.");
            Assert.True(waited.Elapsed < LockWindow, "The other request never queued behind the issue.");
            await Task.Delay(50, Ct);
        }

        prepare.Set();
        var (status, problem) = await other.WaitAsync(LockWindow, Ct);
        send.Set();

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "projects.charge.invoice_electronic"), (status, CodeOf(problem)));
        Assert.Equal(HttpStatusCode.OK, (await issue).Status);
        Assert.Equal("Invoiced|Electronic|FV-1-123", await charged.SourceAsync());
        Assert.Equal(1, await charged.InvoiceRowsAsync());
    }

    [Fact]
    public async Task AnUnconfirmedInvoiceBlocksTheCharge()
    {
        await using var charged = await ArrangeAsync();
        Unanswered(charged.Siigo);

        var invoice = await charged.IssueAsync();

        Assert.Equal("Pending", Text(invoice, "status"));
        Assert.True(invoice.GetProperty("awaitingConfirmation").GetBoolean());
        var charge = await charged.ChargeAsync();
        Assert.Equal("Confirmed", Text(charge, "status"));
        Assert.DoesNotContain("Void", ActionsOf(charge));
        Assert.DoesNotContain("Invoice", ActionsOf(charge));
        var version = await charged.VersionAsync();
        var voided = await charged.VoidAsync(version);
        var manual = await charged.SendAsync(
            HttpMethod.Put, charged.Manual, new { number = "FV-9", issuedOn = "2026-12-20" }, version);
        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "projects.charge.invoice_electronic"), (voided.Status, CodeOf(voided.Body)));
        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "projects.charge.invoice_electronic"), (manual.Status, CodeOf(manual.Body)));

        await charged.IssueAsync();

        var calls = charged.InvoiceCalls();
        Assert.Equal(2, calls.Length);
        Assert.Equal(calls[0].Body, calls[1].Body);
        Assert.Equal(calls[0].Header("Idempotency-Key"), calls[1].Header("Idempotency-Key"));
        Assert.Equal(1, await charged.InvoiceRowsAsync());
    }

    [Fact]
    public async Task AnUnconfirmedInvoiceKeepsTheAcceptedPreInvoice()
    {
        await using var charged = await ArrangeAsync(new ProjectChargeSeedOptions(PreInvoiceRequired: true));
        var (generated, _) = await charged.SendAsync(
            HttpMethod.Post, charged.PreInvoice(), version: await charged.VersionAsync());
        var (accepted, _) = await charged.SendAsync(
            HttpMethod.Post, charged.PreInvoice("/respond"), new { answer = "Accepted" }, await charged.VersionAsync());
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (generated, accepted));
        Unanswered(charged.Siigo);
        Assert.Equal("Pending", Text(await charged.IssueAsync(), "status"));
        var charge = await charged.ChargeAsync();
        Assert.DoesNotContain("VoidPreInvoice", ActionsOf(charge));
        var version = charge.GetProperty("version").GetInt64();

        var (status, problem) = await charged.SendAsync(
            HttpMethod.Post, charged.PreInvoice("/void"), new { reason = "Cambió la cuenta." }, version);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "projects.charge.invoice_electronic"), (status, CodeOf(problem)));
        var kept = await charged.ChargeAsync();
        Assert.Equal(version, kept.GetProperty("version").GetInt64());
        Assert.Equal("Accepted", Text(kept.GetProperty("preInvoice"), "status"));

        // Marcarla como inexistente pide una espera desde el último envío sin respuesta: se corre esa fecha, no el reloj.
        await InvoicingApiHarness.ExecuteAsync(
            charged.World.ConnectionString,
            "UPDATE invoicing.invoices SET last_unanswered_at = last_unanswered_at - interval '1 hour' WHERE tenant_id = @tenant",
            ("tenant", charged.World.TenantId));
        await charged.OkAsync(HttpMethod.Post, charged.Invoice("/resolve"), new { outcome = "missing" });

        var released = await charged.ChargeAsync();
        Assert.Contains("VoidPreInvoice", ActionsOf(released));
        var (voided, answer) = await charged.SendAsync(
            HttpMethod.Post, charged.PreInvoice("/void"), new { reason = "Cambió la cuenta." },
            released.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.OK, voided);
        Assert.Equal("Voided", Text(answer.GetProperty("preInvoice"), "status"));
    }

    [Fact]
    public async Task WithoutAnOrderInForceItIsNotIssued()
    {
        await using var charged = await ArrangeAsync(new ProjectChargeSeedOptions(WithPurchaseOrder: false));

        var (status, problem) = await charged.SendAsync(HttpMethod.Post, charged.Invoice("/issue"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("projects.charge.purchase_order_required", CodeOf(problem));
        Assert.Equal(
            "projects.charge.purchase_order_required", Text(problem.GetProperty("details").GetProperty("missing")[0], "code"));
        Assert.Empty(charged.Siigo.Calls);
        Assert.Equal(0, await charged.InvoiceRowsAsync());
    }

    [Fact]
    public async Task AConfirmedAnnulmentLeavesItBillable()
    {
        await using var charged = await ArrangeAsync();
        var first = await charged.IssueAsync();

        var annulled = await charged.OkAsync(HttpMethod.Post, charged.Invoice("/annulment"));

        Assert.Equal("Annulled", Text(annulled, "status"));
        Assert.False(annulled.GetProperty("orderUnmarkFailed").GetBoolean());
        Assert.Equal("Confirmed||", await charged.SourceAsync());
        var charge = await charged.ChargeAsync();
        Assert.Contains("Void", ActionsOf(charge));
        Assert.Contains("Invoice", ActionsOf(charge));

        var again = await charged.IssueAsync();

        Assert.NotEqual(Text(first, "id"), Text(again, "id"));
        Assert.Equal(2, await charged.InvoiceRowsAsync());
        var calls = charged.InvoiceCalls();
        Assert.Equal(2, calls.Length);
        Assert.NotEqual(calls[0].Header("Idempotency-Key"), calls[1].Header("Idempotency-Key"));
        Assert.Equal("Invoiced|Electronic|FV-1-123", await charged.SourceAsync());
    }

    // Un segundo cobro que EF no puede leer: emitir, marcar y soltar sólo leen el pedido (tarjeta 739). GET …/billing sí los lee todos.
    [Fact]
    public async Task AnotherUnreadableChargeOfTheProjectDoesNotStopTheInvoice()
    {
        await using var charged = await ArrangeAsync();
        await SeedUnreadableChargeAsync(charged);

        var invoice = await charged.IssueAsync();

        Assert.Equal(("Created", "FV-1-123"), (Text(invoice, "status"), Text(invoice, "number")));
        Assert.False(invoice.GetProperty("orderMarkFailed").GetBoolean());
        Assert.Equal("Invoiced|Electronic|FV-1-123", await charged.SourceAsync());

        var annulled = await charged.OkAsync(HttpMethod.Post, charged.Invoice("/annulment"));

        Assert.Equal("Annulled", Text(annulled, "status"));
        Assert.False(annulled.GetProperty("orderUnmarkFailed").GetBoolean());
        Assert.Equal("Confirmed||", await charged.SourceAsync());
    }

    private static async Task SeedUnreadableChargeAsync(Charged charged)
    {
        await using var scope = charged.World.Factory.Services.CreateAsyncScope();
        var charge = ProjectCharge.Mark(
            charged.World.TenantId, charged.Seed.ProjectId, 2, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(100m, 100m, 0m, 19m), Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        // La columna no tiene CHECK y EF Core lanza al leer un nombre que no está en el enum.
        await InvoicingApiHarness.ExecuteAsync(
            charged.World.ConnectionString,
            "UPDATE projects.project_charges SET status = 'Unknown' WHERE id = @id",
            ("id", charge.Id));
    }

    [Fact]
    public async Task TheManualRoutesDoNotTouchIt()
    {
        await using var charged = await ArrangeAsync();
        await charged.IssueAsync();
        var version = await charged.VersionAsync();

        var edited = await charged.SendAsync(
            HttpMethod.Put, charged.Manual, new { number = "FV-9", issuedOn = "2026-12-20" }, version);
        var removed = await charged.SendAsync(HttpMethod.Delete, charged.Manual, new { reason = "Se escribió mal." }, version);

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "projects.charge.invoice_electronic"), (edited.Status, CodeOf(edited.Body)));
        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "projects.charge.invoice_electronic"), (removed.Status, CodeOf(removed.Body)));
        Assert.Equal("Invoiced|Electronic|FV-1-123", await charged.SourceAsync());
    }

    [Fact]
    public async Task WithOnlyOneOfTheTwoPermissionsItIs403()
    {
        await using var charged = await ArrangeAsync();
        using var onlyInvoicing = charged.World.ClientWith(InvoicingPermissions.InvoiceIssue);
        using var onlyProjects = charged.World.ClientWith(ProjectsPermissions.BillingManage);
        // Otra empresa, con los dos permisos, apuntando a la ruta de ésta.
        using var outsider = InvoicingApiHarness.CreateClient(
            charged.World.Factory, Guid.CreateVersion7(), Guid.CreateVersion7(), Both);
        (HttpMethod Method, string Tail, object? Body)[] routes =
        [
            (HttpMethod.Get, "", null),
            (HttpMethod.Post, "/issue", null),
            (HttpMethod.Post, "/stamp", null),
            (HttpMethod.Post, "/resolve", new { outcome = "missing" }),
            (HttpMethod.Post, "/annulment", null),
            (HttpMethod.Get, "/pdf", null),
        ];

        foreach (var (method, tail, body) in routes)
        {
            foreach (var client in new[] { onlyInvoicing, onlyProjects, outsider })
            {
                var (status, _) = await SendWithAsync(client, method, charged.Invoice(tail), body);
                Assert.True(status == HttpStatusCode.Forbidden, $"{method} {tail}: {(int)status}");
            }
        }

        Assert.Equal(0, await charged.InvoiceRowsAsync());
    }

    [Fact]
    public async Task WithTheModuleOffALiveInvoiceDoesNotBlock()
    {
        await using var charged = await ArrangeAsync();
        Unanswered(charged.Siigo);
        await charged.IssueAsync();
        await InvoicingApiHarness.ExecuteAsync(
            charged.World.ConnectionString,
            """
            UPDATE tenancy.tenant_modules SET status = 'inactive', status_changed_at = now()
            WHERE tenant_id = @tenant AND module_key IN ('invoicing', 'siigo')
            """,
            ("tenant", charged.World.TenantId));

        var (status, body) = await charged.VoidAsync(await charged.VersionAsync());

        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {body}");
        Assert.Equal("Voided||", await charged.SourceAsync());
    }

    private static object PaidYesterday() =>
        new { paidOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };

    // Tarjeta 753: la anulación se detiene con el candado del cobro tomado (consultando la factura en Siigo) y el pago tiene que hacer
    // fila; cuando corre ya ve la factura anulada y el cobro no queda pagado.
    [Fact]
    public async Task PayingDuringAnAnnulmentWaitsAndIsRejected()
    {
        using var consulting = new ManualResetEventSlim(false);
        using var answer = new ManualResetEventSlim(false);
        await using var charged = await ArrangeAsync();
        await charged.IssueAsync();
        charged.Siigo.OnRequest($"{InvoicesPath}/{InvoicingWorld.SiigoInvoiceId}", _ =>
        {
            consulting.Set();
            answer.Wait(LockWindow);
            return FakeSiigoApi.Respond(
                HttpStatusCode.OK,
                $$$"""{"id":"{{{InvoicingWorld.SiigoInvoiceId}}}","annulled":true,"stamp":{"status":"Draft"}}""");
        });
        var version = await charged.VersionAsync();

        var annulment = Task.Run(() => charged.SendAsync(HttpMethod.Post, charged.Invoice("/annulment")), Ct);
        Assert.True(await Task.Run(() => consulting.Wait(LockWindow, Ct), Ct), "The annulment never reached Siigo.");
        var payment = charged.SendAsync(HttpMethod.Put, charged.Payment, PaidYesterday(), version);
        var key = ProjectChargeInvoiceLock.KeyFor(charged.World.TenantId, charged.Seed.ChargeId);
        var waited = Stopwatch.StartNew();
        while (await charged.World.UngrantedAdvisoryLocksAsync(key) == 0)
        {
            Assert.False(payment.IsCompleted, "The payment did not wait for the annulment.");
            Assert.True(waited.Elapsed < LockWindow, "The payment never queued behind the annulment.");
            await Task.Delay(50, Ct);
        }

        answer.Set();
        var (status, problem) = await payment.WaitAsync(LockWindow, Ct);

        Assert.Equal(HttpStatusCode.OK, (await annulment).Status);
        // Según quién llegue primero tras el candado, el cobro aún lleva la anulada (422) o ya se soltó y cambió de versión (412).
        Assert.True(
            (status == HttpStatusCode.UnprocessableEntity && CodeOf(problem) == "projects.charge.not_invoiced")
            || status == HttpStatusCode.PreconditionFailed,
            $"{(int)status}: {problem}");
        Assert.Equal("Confirmed||", await charged.SourceAsync());
    }

    // Con Facturación electrónica apagada nadie podría terminar de soltarlo: la anulada no frena el pago.
    [Fact]
    public async Task WithTheModuleOffAnAnnulledInvoiceDoesNotStopThePayment()
    {
        await using var charged = await ArrangeAsync();
        await charged.IssueAsync();
        await InvoicingApiHarness.ExecuteAsync(
            charged.World.ConnectionString,
            "UPDATE invoicing.invoices SET status = 'Annulled' WHERE tenant_id = @tenant",
            ("tenant", charged.World.TenantId));
        await InvoicingApiHarness.ExecuteAsync(
            charged.World.ConnectionString,
            """
            UPDATE tenancy.tenant_modules SET status = 'inactive', status_changed_at = now()
            WHERE tenant_id = @tenant AND module_key IN ('invoicing', 'siigo')
            """,
            ("tenant", charged.World.TenantId));

        var (status, body) = await charged.SendAsync(
            HttpMethod.Put, charged.Payment, PaidYesterday(), await charged.VersionAsync());

        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {body}");
        Assert.Equal("Paid|Electronic|FV-1-123", await charged.SourceAsync());
    }

    [Fact]
    public async Task ThePdfComesFromTheProvider()
    {
        await using var charged = await ArrangeAsync();
        await charged.IssueAsync();

        using var response = await charged.Client.GetAsync(charged.Invoice("/pdf"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("%PDF-1.4"u8.ToArray(), await response.Content.ReadAsByteArrayAsync(Ct));
    }
}
