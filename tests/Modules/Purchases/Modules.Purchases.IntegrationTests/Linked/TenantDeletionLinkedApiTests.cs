using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Tenancy.Infrastructure;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Spec 2026-12-09, criterio 2: eliminar una empresa vinculada a otra no rompe a la otra. Dos empresas con la relación armada por el
/// camino real (el mayorista invita, el distribuidor acepta vinculando su tenant), una orden de compra enviada que creó su pedido
/// en el mayorista, y la eliminación de una de las dos por la consola del operador (inactivar, solicitar, y una pasada del worker).
/// Se mira lo que la otra empresa ve por sus pantallas, no sólo las filas.
/// </summary>
public sealed class TenantDeletionLinkedApiTests
{
    private const string ApprovedEvent = "quotations.order.wholesale-approved.v1";

    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] OperatorPermissions =
        ["operator.tenants.read", "operator.tenants.manage", "operator.tenants.delete"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DeletingTheDistributorKeepsTheWholesalerOrdersWithoutTheLink()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        using var world = await LinkedPurchasesHarness.NewWorldAsync(factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var wholesaleOrderId = await world.WholesaleOrderIdAsync(sent.Id);
        var wholesalerId = world.WholesalerTenant.TenantId;
        var distributorBefore = await world.DistributorDetailAsync();
        Assert.NotNull(distributorBefore.DistributorTenant);

        await DeleteTenantAsync(factory, world.BuyerTenant.TenantId);

        // El pedido del mayorista se pinta y se lista sin el vínculo.
        var detail = await GetJsonAsync(world.Wholesaler, OrderUrl(wholesalerId, wholesaleOrderId));
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("wholesale").ValueKind);
        Assert.Equal("Wholesale", detail.GetProperty("order").GetProperty("source").GetString());
        var list = await GetJsonAsync(world.Wholesaler, $"/api/v1/tenants/{wholesalerId}/orders");
        Assert.Contains(
            wholesaleOrderId, list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));

        // Aprobarlo antes daba 500 (el evento mayorista exige el vínculo); ahora aprueba sin evento de vuelta.
        var approve = await world.Wholesaler.PostAsync($"{OrderUrl(wholesalerId, wholesaleOrderId)}/approve", null, Ct);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(
            0,
            await ScalarAsync<int>(
                factory,
                $"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages
                WHERE event_name = {ApprovedEvent} AND payload ->> 'orderId' = {wholesaleOrderId.ToString()}
                """));

        // La relación del mayorista conserva su estado y su cliente, y la pantalla la pinta sin tenant.
        var distributor = await world.DistributorDetailAsync();
        Assert.Null(distributor.DistributorTenant);
        Assert.Equal((distributorBefore.Status, distributorBefore.CustomerId), (distributor.Status, distributor.CustomerId));
        Assert.Equal(distributorBefore.Version + 1, distributor.Version);

        Assert.Equal(1, await AuditCountAsync(factory, wholesalerId, "quotation.order.wholesale_buyer_released"));
        Assert.Equal(1, await AuditCountAsync(factory, wholesalerId, "wholesale.distributor.tenant_released"));
    }

    [Fact]
    public async Task DeletingTheWholesalerKeepsTheDistributorOrdersWithoutTheLink()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        using var world = await LinkedPurchasesHarness.NewWorldAsync(factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var buyerId = world.BuyerTenant.TenantId;
        var number = (await GetJsonAsync(world.Buyer, OrderUrl(buyerId, sent.Id, purchases: true)))
            .GetProperty("linked").GetProperty("orderNumber").GetString();
        Assert.False(string.IsNullOrEmpty(number));

        await DeleteTenantAsync(factory, world.WholesalerTenant.TenantId);

        // La orden del distribuidor sigue, ahora en modo externo y con el número que se le dio.
        var order = await GetJsonAsync(world.Buyer, OrderUrl(buyerId, sent.Id, purchases: true));
        Assert.Equal(PurchaseOrderModes.External, order.GetProperty("mode").GetString());
        Assert.False(order.GetProperty("supplier").GetProperty("isLinked").GetBoolean());
        Assert.Equal("Sent", order.GetProperty("status").GetString());
        Assert.Equal(number, order.GetProperty("linked").GetProperty("orderNumber").GetString());

        // Su proveedor sigue, sin vínculo, y la desvinculación quedó auditada.
        var supplier = await GetJsonAsync(world.Buyer, $"/api/v1/tenants/{buyerId}/suppliers/{world.SupplierId}");
        Assert.Equal(world.SupplierId, supplier.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, supplier.GetProperty("linkedTenant").ValueKind);
        Assert.Equal(1, await AuditCountAsync(factory, buyerId, "suppliers.supplier.unlinked"));
        Assert.Equal(1, await AuditCountAsync(factory, buyerId, "purchases.order.supplier_tenant_released"));

        // Anularla sigue el flujo externo: 200, sin llamar al mayorista que ya no existe.
        var cancelled = await TransitionAsync(world.Buyer, buyerId, await GetOrderAsync(world.Buyer, buyerId, sent.Id), "cancel");
        Assert.Equal("Cancelled", cancelled.Status);
    }

    private static string OrderUrl(Guid tenantId, Guid orderId, bool purchases = false) =>
        purchases ? PurchasesApiHarness.OrderUrl(tenantId, orderId) : $"/api/v1/tenants/{tenantId}/orders/{orderId}";

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} -> {(int)response.StatusCode} {await BodyAsync(response)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    /// <summary>Cuántas veces quedó auditada una acción en una empresa. Cada módulo audita a su manera: Compras y Mayorista escriben
    /// <c>audit.entries</c> en la misma transacción, y Cotizaciones y Proveedores publican el evento en el outbox de plataforma; se
    /// cuentan las dos.</summary>
    private static Task<int> AuditCountAsync(QepApiFactory factory, Guid tenantId, string action) =>
        ScalarAsync<int>(
            factory,
            $"""
            SELECT (
                (SELECT count(*) FROM audit.entries WHERE tenant_id = {tenantId} AND action = {action})
                + (SELECT count(*) FROM platform.outbox_messages
                   WHERE event_name = 'platform.audit.recorded.v1' AND payload ->> 'action' = {action}
                     AND payload ->> 'tenantId' = {tenantId.ToString()}))::int AS "Value"
            """);

    // El worker de eliminación no corre solo: la prueba decide cuándo pasa (DrainAsync).
    private static QepApiFactory Host(string connectionString) =>
        new(
            connectionString,
            services => services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(TenantDeletionWorker))),
            OperatorTenantId);

    private static string OperatorUrl(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/{path}";

    /// <summary>Lo que hace el operador: inactivar la empresa, pedir su eliminación y una pasada del worker. Falla si la solicitud
    /// responde otra cosa que 202 (por ejemplo <c>deletion_unsupported_data</c>) o si la empresa sigue en pie.</summary>
    private static async Task DeleteTenantAsync(QepApiFactory factory, Guid tenantId)
    {
        using var operatorClient = CreateClient(factory, Guid.CreateVersion7(), OperatorTenantId, OperatorPermissions);
        var detail = await GetJsonAsync(operatorClient, OperatorUrl($"tenants/{tenantId}"));
        using var suspend = new HttpRequestMessage(HttpMethod.Post, OperatorUrl($"tenants/{tenantId}/status"))
        {
            Content = JsonContent.Create(new { status = "inactive", reason = "cancellation", note = (string?)null }),
        };
        suspend.Headers.TryAddWithoutValidation("If-Match", $"\"{detail.GetProperty("version").GetInt64()}\"");
        var suspended = await operatorClient.SendAsync(suspend, Ct);
        Assert.True(suspended.StatusCode == HttpStatusCode.OK, await BodyAsync(suspended));
        var inactive = await suspended.Content.ReadFromJsonAsync<JsonElement>(Ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, OperatorUrl($"tenants/{tenantId}/deletion"))
        {
            Content = JsonContent.Create(new { confirmationSlug = inactive.GetProperty("slug").GetString(), note = "Empresa de pruebas" }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{inactive.GetProperty("version").GetInt64()}\"");
        var accepted = await operatorClient.SendAsync(request, Ct);
        Assert.True(accepted.StatusCode == HttpStatusCode.Accepted, await BodyAsync(accepted));

        await ActivatorUtilities.CreateInstance<TenantDeletionWorker>(factory.Services).DrainAsync(Ct);

        Assert.Equal(
            0,
            await ScalarAsync<int>(factory, $"""SELECT count(*)::int AS "Value" FROM tenancy.tenants WHERE id = {tenantId}"""));
    }
}
