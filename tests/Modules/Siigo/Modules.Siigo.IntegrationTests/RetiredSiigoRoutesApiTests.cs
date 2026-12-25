using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Tarjeta 511 (CA-1, CA-3): las 14 rutas viejas de Siigo ya no existen y lo que dejaron escrito se sigue leyendo por las rutas de
/// Facturación electrónica. Las rutas van escritas a mano, con su verbo.
/// </summary>
public sealed class RetiredSiigoRoutesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // El cliente tiene todos los permisos, los viejos y los nuevos: un 404 no puede ser falta de acceso.
    private static readonly string[] EveryPermission =
    [
        .. SiigoInvoicingHarness.InvoicerPermissions,
        "invoicing.calls.read",
        "siigo.settings.manage",
        "siigo.invoice.issue",
        "siigo.calls.read",
    ];

    private static readonly (string Method, string Route)[] RetiredRoutes =
    [
        ("GET", "/orders/{order}/siigo-invoice/availability"),
        ("GET", "/orders/{order}/siigo-invoice/preview"),
        ("GET", "/orders/{order}/siigo-invoice"),
        ("GET", "/orders/{order}/siigo-invoice/{invoice}/pdf"),
        ("POST", "/orders/{order}/siigo-invoice/{invoice}/send-whatsapp"),
        ("POST", "/orders/{order}/siigo-invoice/stamp"),
        ("POST", "/orders/{order}/siigo-invoice/resolve"),
        ("POST", "/orders/{order}/siigo-invoice/annulment"),
        ("GET", "/siigo/call-failures"),
        ("GET", "/siigo/call-failures/{failure}"),
        ("POST", "/siigo/invoice-batches"),
        ("GET", "/siigo/invoice-batches"),
        ("GET", "/siigo/invoice-batches/{batch}"),
        ("PUT", "/siigo/connections/{connection}/company"),
    ];

    // Un solo mundo con una factura recorre las 14: ninguna escribe nada, así que las lecturas neutras se miran al final.
    [Fact]
    public async Task ARetiredRouteIs404()
    {
        await using var lease = await RentAsync();
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);
        var item = await SiigoInvoicingHarness.RunBatchOfOneAsync(world);
        Assert.Equal("Invoiced", item.GetProperty("status").GetString());
        var invoiceId = (await SiigoInvoicingHarness.ReadAsync(await world.Client.GetAsync(world.BaseRoute, Ct)))[0].GetProperty("id").GetGuid();
        var batchId = await ScalarAsync<Guid>(world.ConnectionString, "SELECT id FROM invoicing.invoice_batches");
        var failureId = await SeedCallFailureAsync(world);
        var tenantRoute = $"/api/v1/tenants/{world.TenantId}";
        using var client = CreateClient(world.Factory, world.Tenant.OwnerUserId, world.TenantId, EveryPermission);
        var alive = new List<string>();

        foreach (var (method, route) in RetiredRoutes)
        {
            using var request = new HttpRequestMessage(
                new HttpMethod(method),
                tenantRoute + route
                    .Replace("{order}", world.OrderId.ToString(), StringComparison.Ordinal)
                    .Replace("{invoice}", invoiceId.ToString(), StringComparison.Ordinal)
                    .Replace("{failure}", failureId.ToString(), StringComparison.Ordinal)
                    .Replace("{batch}", batchId.ToString(), StringComparison.Ordinal)
                    .Replace("{connection}", world.ConnectionId.ToString(), StringComparison.Ordinal));
            if (method != "GET")
            {
                request.Content = JsonContent.Create(
                    new { orderIds = new[] { world.OrderId }, companyId = world.Company.Id, kind = "Order", outcome = "missing" });
                request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            }

            using var response = await client.SendAsync(request, Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            var hasCode = body.Length > 0 && JsonDocument.Parse(body).RootElement.TryGetProperty("code", out _);
            if (response.StatusCode != HttpStatusCode.NotFound || hasCode)
            {
                alive.Add($"{method} {route}: {(int)response.StatusCode} {body}");
            }
        }

        Assert.True(alive.Count == 0, "These retired routes still answer: " + string.Join(" | ", alive));
        var invoices = await SiigoInvoicingHarness.ReadAsync(await client.GetAsync(world.BaseRoute, Ct));
        Assert.Equal(invoiceId, invoices[0].GetProperty("id").GetGuid());
        var batch = await SiigoInvoicingHarness.ReadAsync(await client.GetAsync($"{tenantRoute}/invoicing/batches/{batchId}", Ct));
        Assert.Equal(batchId, batch.GetProperty("id").GetGuid());
        var failure = await SiigoInvoicingHarness.ReadAsync(await client.GetAsync($"{tenantRoute}/invoicing/call-failures/{failureId}", Ct));
        Assert.Equal(failureId, failure.GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("invoicing.settings.manage", HttpStatusCode.OK)]
    [InlineData("siigo.settings.manage", HttpStatusCode.Forbidden)]
    public async Task TheConnectionSettingsNeedOnlyTheInvoicingPermission(string permission, HttpStatusCode expected)
    {
        await using var lease = await RentAsync();
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);
        // Sin fila siigo: la configuración se entra sólo con invoicing.
        Assert.Equal(
            0L,
            await ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM tenancy.tenant_modules WHERE module_key = 'siigo'"));
        using var client = CreateClient(world.Factory, world.Tenant.OwnerUserId, world.TenantId, permission);

        using var response = await client.GetAsync(
            $"/api/v1/tenants/{world.TenantId}/siigo/connections/{world.ConnectionId}/settings", Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<Guid> SeedCallFailureAsync(SiigoInvoicingHarness.InvoicingWorld world)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            world.ConnectionString,
            """
            INSERT INTO invoicing.call_failures
                (id, tenant_id, provider_key, connection_id, operation, method, path, status, reason, idempotency_key, provider_invoice_id,
                 request_curl, response_body, trace_id, occurred_at)
            VALUES (@id, @tenant, 'siigo', @connection, 'InvoiceCreate', 'POST', 'v1/invoices', 400, 'http_400', 'abc123', 'sid-1',
                'curl.exe', 'SENTINEL-RESPONSE', 'trace-1', now() - interval '5 minutes')
            """,
            ("id", id),
            ("tenant", world.TenantId),
            ("connection", world.ConnectionId));
        return id;
    }
}
