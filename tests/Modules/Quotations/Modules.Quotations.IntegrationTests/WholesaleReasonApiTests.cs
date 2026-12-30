using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Tarjeta 941: el motivo de cada ajuste de un pedido mayorista, por HTTP. El pedido de
/// <c>CreateWholesaleOrderAsync</c> trae una línea de 1 × 90.000. El JSON se lee crudo porque es el contrato.</summary>
public sealed class WholesaleReasonApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    private static string OrderUrl(Guid tenantId, Guid orderId) => $"{OrdersUrl(tenantId)}/{orderId}";

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, Guid tenantId, Guid orderId) =>
        await ReadAsync(await client.GetAsync(OrderUrl(tenantId, orderId), Ct));

    private static async Task<HttpResponseMessage> PutAsync(
        HttpClient client, Guid tenantId, Guid orderId, SaveOrderEditsRequest body)
    {
        var current = await GetAsync(client, tenantId, orderId);
        using var request = new HttpRequestMessage(HttpMethod.Put, OrderUrl(tenantId, orderId))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{current.GetProperty("order").GetProperty("version").GetInt64()}\"");
        return await client.SendAsync(request, Ct);
    }

    private static SaveOrderEditsRequest Edits(
        IReadOnlyList<OrderEditItemRequest> items, params (Guid VariantId, string? Reason)[] reasons) =>
        new(items, null, null)
        {
            WholesaleReasons = reasons.Length == 0
                ? null
                : reasons.Select(entry => new WholesaleReasonRequest(entry.VariantId, entry.Reason)).ToArray(),
        };

    private static (Guid VariantId, string Name, decimal Requested, string? Reason)[] AdjustmentsOf(JsonElement detail) =>
        detail.GetProperty("wholesaleAdjustments")
            .EnumerateArray()
            .Select(value => (
                value.GetProperty("variantId").GetGuid(),
                value.GetProperty("name").GetString()!,
                value.GetProperty("requestedQuantity").GetDecimal(),
                value.GetProperty("reason").GetString()))
            .ToArray();

    // Como lo deja un pod viejo: sin la captura de lo pedido. La base es la del contenedor de la prueba.
    private static async Task DropTheCaptureAsync(QepApiFactory factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Database
            .ExecuteSqlAsync($"DELETE FROM quotations.order_requested_lines WHERE order_id = {orderId}", Ct);
    }

    [Fact]
    public async Task ACreatedOrderStoresWhatWasRequested()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);

        await using var scope = factory.Services.CreateAsyncScope();
        var order = await scope.ServiceProvider.GetRequiredService<IOrderRepository>()
            .FindByIdAsync(tenantId, new OrderId(orderId), Ct);

        var requested = Assert.Single(order!.RequestedLines);
        Assert.Equal((variantId, 1m, 90_000m), (requested.VariantId, requested.Quantity, requested.UnitPrice));
    }

    [Fact]
    public async Task TheReasonIsSavedAndComesBackAfterAnotherEdit()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);

        await ReadAsync(await PutAsync(
            client, tenantId, orderId, Edits([new OrderEditItemRequest(variantId, 3m)], (variantId, "Venía en caja de 3"))));
        await ReadAsync(await PutAsync(client, tenantId, orderId, Edits([new OrderEditItemRequest(variantId, 2m)])));
        var detail = await GetAsync(client, tenantId, orderId);

        var adjustment = Assert.Single(AdjustmentsOf(detail));
        Assert.Equal((variantId, 1m, "Venía en caja de 3"), (adjustment.VariantId, adjustment.Requested, adjustment.Reason));
        Assert.False(string.IsNullOrEmpty(adjustment.Name));
    }

    [Fact]
    public async Task ARemovedLineStaysInTheAdjustmentsWithItsReason()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        var added = await CreateProductWithScalesAsync(client, tenantId);

        await ReadAsync(await PutAsync(
            client, tenantId, orderId, Edits([new OrderEditItemRequest(added, 1m)], (variantId, "Descontinuado"))));
        var detail = await GetAsync(client, tenantId, orderId);

        var adjustment = Assert.Single(AdjustmentsOf(detail));
        Assert.Equal((variantId, 1m, "Descontinuado"), (adjustment.VariantId, adjustment.Requested, adjustment.Reason));
        Assert.Equal(added, Assert.Single(detail.GetProperty("items").EnumerateArray()).GetProperty("variantId").GetGuid());
    }

    [Fact]
    public async Task ATooLongReasonIs422OnItsField()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);

        var problem = await ReadAsync(
            await PutAsync(
                client, tenantId, orderId,
                Edits([new OrderEditItemRequest(variantId, 3m)], (variantId, new string('x', 201)))),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("wholesaleReasons[0].reason", out var _), problem.ToString());
    }

    [Theory]
    [InlineData("put")]
    [InlineData("preview")]
    public async Task ANullReasonEntryIs422(string route)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        var body = Edits([new OrderEditItemRequest(variantId, 3m)]) with { WholesaleReasons = [null!] };

        var response = route == "put"
            ? await PutAsync(client, tenantId, orderId, body)
            : await client.PostAsJsonAsync($"{OrderUrl(tenantId, orderId)}/preview", body, Ct);
        var problem = await ReadAsync(response, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("wholesaleReasons[0]", out var _), problem.ToString());
    }

    [Fact]
    public async Task AReasonWithANullCharacterIs422OnItsField()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);

        var problem = await ReadAsync(
            await PutAsync(client, tenantId, orderId, Edits([new OrderEditItemRequest(variantId, 3m)], (variantId, "a\0b"))),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("wholesaleReasons[0].reason", out var _), problem.ToString());
    }

    // Dos guardados a la vez de un pedido sin captura lo capturan los dos; el segundo choca con PK_order_requested_lines y sale
    // como la concurrencia que es, no como un 500 con el nombre de la constraint.
    [Fact]
    public async Task CapturingTheSameOrderTwiceAtOnceIsAConcurrencyConflict()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, _) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        await DropTheCaptureAsync(factory, orderId);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstOrder = await first.ServiceProvider.GetRequiredService<IOrderRepository>()
            .FindByIdAsync(tenantId, new OrderId(orderId), Ct);
        var secondOrder = await second.ServiceProvider.GetRequiredService<IOrderRepository>()
            .FindByIdAsync(tenantId, new OrderId(orderId), Ct);
        firstOrder!.CaptureRequestedLines();
        secondOrder!.CaptureRequestedLines();
        await first.ServiceProvider.GetRequiredService<IQuotationsUnitOfWork>().SaveChangesAsync(Ct);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            second.ServiceProvider.GetRequiredService<IQuotationsUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    [Fact]
    public async Task ReasonsOnAManualOrderAre422()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var created = await ReadAsync(
            await client.PostAsJsonAsync(
                OrdersUrl(tenantId),
                new CreateOrderRequest(
                    clientId, "Transferencia", null, false, null, null,
                    new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                    [new OrderEditItemRequest(productId, 1m)], []),
                Ct),
            HttpStatusCode.Created);
        var orderId = created.GetProperty("order").GetProperty("id").GetGuid();

        var problem = await ReadAsync(
            await PutAsync(
                client, tenantId, orderId, Edits([new OrderEditItemRequest(productId, 2m)], (productId, "Motivo"))),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("order.wholesale.source_invalid", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ThePreviewShowsTheAdjustmentsAndSavesNothing()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        var before = await GetAsync(client, tenantId, orderId);

        var preview = await ReadAsync(await client.PostAsJsonAsync(
            $"{OrderUrl(tenantId, orderId)}/preview",
            new PreviewOrderEditsRequest([new OrderEditItemRequest(variantId, 3m)], null, null)
            {
                WholesaleReasons = [new WholesaleReasonRequest(variantId, "Venía en caja de 3")],
            },
            Ct));
        var after = await GetAsync(client, tenantId, orderId);

        var adjustment = Assert.Single(AdjustmentsOf(preview));
        Assert.Equal((variantId, 1m, "Venía en caja de 3"), (adjustment.VariantId, adjustment.Requested, adjustment.Reason));
        Assert.Empty(AdjustmentsOf(after));
        Assert.Equal(
            before.GetProperty("order").GetProperty("version").GetInt64(),
            after.GetProperty("order").GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task AnOrderFromBeforeTheChangeIsCapturedOnItsFirstEdit()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        await DropTheCaptureAsync(factory, orderId);
        var before = await GetAsync(client, tenantId, orderId);

        await ReadAsync(await PutAsync(
            client, tenantId, orderId, Edits([new OrderEditItemRequest(variantId, 3m)], (variantId, "Venía en caja de 3"))));
        var after = await GetAsync(client, tenantId, orderId);

        Assert.Empty(AdjustmentsOf(before));
        var adjustment = Assert.Single(AdjustmentsOf(after));
        Assert.Equal((variantId, 1m, "Venía en caja de 3"), (adjustment.VariantId, adjustment.Requested, adjustment.Reason));
    }

    [Fact]
    public async Task AnOrderEditedBeforeTheChangeKeepsWorkingWithoutReasons()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        await ReadAsync(await PutAsync(client, tenantId, orderId, Edits([new OrderEditItemRequest(variantId, 3m)])));
        await DropTheCaptureAsync(factory, orderId);

        var saved = await ReadAsync(await PutAsync(
            client, tenantId, orderId, Edits([new OrderEditItemRequest(variantId, 5m)], (variantId, "Motivo"))));
        var approval = await client.PostAsync($"{OrderUrl(tenantId, orderId)}/approve", null, Ct);

        Assert.Empty(AdjustmentsOf(saved));
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
    }

    [Fact]
    public async Task AddingARemovedLineBackThroughTheItemsRouteRestoresIt()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        var added = await CreateProductWithScalesAsync(client, tenantId);
        await ReadAsync(await PutAsync(
            client, tenantId, orderId, Edits([new OrderEditItemRequest(added, 1m)], (variantId, "Descontinuado"))));

        await ReadAsync(await client.PostAsJsonAsync(
            $"{OrderUrl(tenantId, orderId)}/items",
            new AddOrderItemsRequest([new OrderItemAdditionRequest(variantId, 1m)]),
            Ct));
        var saved = await ReadAsync(await PutAsync(
            client, tenantId, orderId,
            Edits([new OrderEditItemRequest(added, 1m), new OrderEditItemRequest(variantId, 1m, 90_000m)])));

        Assert.Empty(AdjustmentsOf(saved));
        var line = Assert.Single(
            saved.GetProperty("items").EnumerateArray(), item => item.GetProperty("variantId").GetGuid() == variantId);
        Assert.True(line.GetProperty("fromPurchaseOrder").GetBoolean());
    }
}
