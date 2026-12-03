using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Shopify.Application;
using Qep.Testing;
using static Modules.Shopify.IntegrationTests.ShopifyApiHarness;

namespace Modules.Shopify.IntegrationTests;

/// <summary>Spec 2026-10-15 §5.1 y §12 contra el host: firma antes de tocar la base (401 sin fila), una fila por
/// <c>X-Shopify-Webhook-Id</c> aunque Shopify reintente, tope del cuerpo (413) y exención de CSRF por el prefijo
/// <c>/api/webhooks/</c>, que sólo se ve con el stub de auth apagado (CLAUDE.md).</summary>
public sealed class ShopifyWebhookApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<long> CountDeliveriesAsync(string connectionString) =>
        ScalarAsync<long>(connectionString, "SELECT count(*) FROM shopify.webhook_deliveries");

    [Fact]
    public async Task WebhookSignedReturns200AndRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        using var client = factory.CreateUntrackedClient();
        var webhookId = Guid.CreateVersion7().ToString();

        var response = await PostWebhookAsync(client, "orders/create", webhookId, OrderFixture("taxes-included"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await CountDeliveriesAsync(connectionString));
        Assert.Equal(
            $"orders/create|{Shop}|2026-10|0|pending|#1001",
            await ScalarAsync<string>(
                connectionString,
                """
                SELECT topic || '|' || shop_domain || '|' || api_version || '|' || attempts || '|'
                       || CASE WHEN processed_at IS NULL THEN 'pending' ELSE 'processed' END || '|' || (payload->>'name')
                FROM shopify.webhook_deliveries WHERE webhook_id = @webhookId
                """,
                ("webhookId", webhookId)));
    }

    [Fact]
    public async Task WebhookUnsignedReturns401NoRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        using var client = factory.CreateUntrackedClient();
        var body = OrderFixture("taxes-included");

        var unsigned = await PostWebhookAsync(client, "orders/create", Guid.CreateVersion7().ToString(), body, signature: null);
        var otherSecret = await PostWebhookAsync(
            client, "orders/create", Guid.CreateVersion7().ToString(), body, signature: Sign(body, "another-app-secret"));
        var tampered = await PostWebhookAsync(
            client, "orders/create", Guid.CreateVersion7().ToString(), Encoding.UTF8.GetBytes("{\"id\":1}"), signature: Sign(body));

        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, otherSecret.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);
        Assert.Contains("shopify.webhook.signature_invalid", await unsigned.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0L, await CountDeliveriesAsync(connectionString));
    }

    [Fact]
    public async Task WebhookDuplicateOneRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        using var client = factory.CreateUntrackedClient();
        var webhookId = Guid.CreateVersion7().ToString();

        var first = await PostWebhookAsync(client, "orders/create", webhookId, OrderFixture("taxes-included"));
        var retry = await PostWebhookAsync(client, "orders/create", webhookId, OrderFixture("taxes-included"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(1L, await CountDeliveriesAsync(connectionString));
    }

    [Fact]
    public async Task WebhookTooLargeReturns413()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        using var client = factory.CreateUntrackedClient();
        // 1 MiB + 1 byte de JSON válido, firmado: el tope va antes que la firma.
        var body = Encoding.UTF8.GetBytes("{\"note\":\"" + new string('a', 1_048_577 - 11) + "\"}");
        Assert.Equal(1_048_577, body.Length);

        var response = await PostWebhookAsync(client, "orders/create", Guid.CreateVersion7().ToString(), body);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0L, await CountDeliveriesAsync(connectionString));
    }

    [Fact]
    public async Task WebhookIsExemptFromCsrf()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithRealAuthentication), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        using var realAuth = factory.WithRealAuthentication();
        using var client = realAuth.CreateClient();

        var webhook = await PostWebhookAsync(client, "orders/create", Guid.CreateVersion7().ToString(), OrderFixture("taxes-included"));
        // El contraste: con el stub apagado el middleware existe, y una ruta que no es webhook sin X-Qep-Client da 403.
        var tenantRoute = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{Guid.CreateVersion7()}/integrations/shopify/link", new { installId = Guid.CreateVersion7() }, Ct);

        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        Assert.Equal(1L, await CountDeliveriesAsync(connectionString));
        Assert.Equal(HttpStatusCode.Forbidden, tenantRoute.StatusCode);
        Assert.Contains("X-Qep-Client", await tenantRoute.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    // Un descarte determinista (sin X-Shopify-Webhook-Id) responde 200 —reintentar da lo mismo— pero deja un aviso en
    // el log, con el motivo y sin el cuerpo.
    [Fact]
    public async Task WebhookSignedButNotEnqueueableReturns200NoRowAndWarns()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var logs = new RecordingLoggerProvider();
        using var factory = new QepApiFactory(connectionString) { ConfigureTestServices = services => services.AddSingleton<ILoggerProvider>(logs) };
        using var client = factory.CreateUntrackedClient();

        var response = await PostWebhookAsync(client, "customers/data_request", webhookId: "", Encoding.UTF8.GetBytes(SecretBody));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0L, await CountDeliveriesAsync(connectionString));
        var warning = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("missing_headers", StringComparison.Ordinal));
        Assert.Contains("customers/data_request", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains(SecretMarker, StringComparison.Ordinal));
    }

    // Un fallo al encolar (la base) responde no-2xx para que Shopify reintente, también con su aviso sin el cuerpo.
    [Fact]
    public async Task WebhookEnqueueFailureReturnsNon2xxAndWarns()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var logs = new RecordingLoggerProvider();
        using var factory = new QepApiFactory(connectionString)
        {
            ConfigureTestServices = services =>
            {
                services.AddSingleton<ILoggerProvider>(logs);
                services.AddScoped<IShopifyWebhookDeliveries, FailingDeliveries>();
            },
        };
        using var client = factory.CreateUntrackedClient();

        var response = await PostWebhookAsync(client, "customers/redact", "wh-down", Encoding.UTF8.GetBytes(SecretBody));

        Assert.False(response.IsSuccessStatusCode, $"Expected a non-2xx, got {(int)response.StatusCode}.");
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning
            && entry.Message.Contains("wh-down", StringComparison.Ordinal)
            && entry.Message.Contains("customers/redact", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains(SecretMarker, StringComparison.Ordinal));
    }

    // "\u0000" pasa JsonDocument y lo rechaza el jsonb. Antes, 500 y 48 horas de reintentos; ahora, descarte determinista.
    [Fact]
    public async Task WebhookBodyWithANulEscapeReturns200NoRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        using var client = factory.CreateUntrackedClient();

        var response = await PostWebhookAsync(
            client, "orders/create", Guid.CreateVersion7().ToString(), Encoding.UTF8.GetBytes("""{"id":1,"note":"a\u0000b"}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0L, await CountDeliveriesAsync(connectionString));
    }

    // La cabecera del dominio no va firmada; un cuerpo firmado de una tienda reenviado con la cabecera de otra no entra.
    [Fact]
    public async Task WebhookShopDomainMismatchReturns200NoRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        using var client = factory.CreateUntrackedClient();

        var response = await PostWebhookAsync(
            client, "shop/redact", Guid.CreateVersion7().ToString(),
            Encoding.UTF8.GetBytes("""{"shop_id":1,"shop_domain":"otra-tienda.myshopify.com"}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0L, await CountDeliveriesAsync(connectionString));
    }

    private const string SecretMarker = "comprador-secreto@example.com";

    private const string SecretBody =
        """{"shop_id":1,"shop_domain":"mi-tienda.myshopify.com","customer":{"id":7,"email":""" + "\"" + SecretMarker + "\"}}";

    private sealed class FailingDeliveries : IShopifyWebhookDeliveries
    {
        public Task<bool> EnqueueAsync(ShopifyWebhookEnvelope envelope, DateTimeOffset receivedAt, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The database is down.");

        public Task<int> DeleteByShopDomainAsync(string shopDomain, long exceptDeliveryId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The database is down.");
    }
}
