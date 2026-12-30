using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Las existencias de una prueba de Quotations, sembradas por los caminos reales del WMS: la bodega y el ajuste por sus
/// endpoints, y las reservas aplicando el evento de pedido que Quotations dejó en el outbox. Nada se escribe por SQL, así que
/// la prueba se rompe si el WMS cambia cómo guarda o cómo reserva.</summary>
internal static class WmsStockSeeding
{
    private const string OrderCreated = "quotations.order.created.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Root(Guid tenantId) => $"/api/v1/tenants/{tenantId}/wms";

    /// <summary>Un cliente del mismo usuario con los permisos del WMS que la siembra necesita, para no dárselos al de la prueba.</summary>
    public static HttpClient CreateWmsClient(QepApiFactory factory, Guid tenantId, Guid userId) =>
        CreateClient(
            factory, userId.ToString(), tenantId.ToString(), WmsPermissions.WarehouseManage, WmsPermissions.OwnerManage,
            WmsPermissions.DocumentRead, WmsPermissions.AdjustmentPropose, WmsPermissions.AdjustmentApprove, WmsPermissions.ProfileManage);

    public static async Task<(Guid WarehouseId, Guid BinId)> CreateWarehouseWithBinAsync(HttpClient wms, Guid tenantId, string code)
    {
        var warehouse = await ReadAsync(await wms.PostAsJsonAsync(
            $"{Root(tenantId)}/warehouses", new { code, name = $"Bodega {code}" }, Ct));
        var warehouseId = warehouse.GetProperty("id").GetGuid();
        var locationsUrl = $"{Root(tenantId)}/warehouses/{warehouseId}/locations";
        var zone = await ReadAsync(await wms.PostAsJsonAsync(
            locationsUrl, new LocationRequest(null, "A", "Zone", "Storage", false, false, null, null, null, 0, null), Ct));
        var bin = await ReadAsync(await wms.PostAsJsonAsync(
            locationsUrl,
            new LocationRequest(zone.GetProperty("id").GetGuid(), "A-01", "Bin", "Picking", true, true, null, null, null, 0, null),
            Ct));
        return (warehouseId, bin.GetProperty("id").GetGuid());
    }

    public static async Task<Guid> CreateClientOwnerAsync(HttpClient wms, Guid tenantId, string name)
    {
        var owner = await ReadAsync(await wms.PostAsJsonAsync($"{Root(tenantId)}/owners", new CreateOwnerRequest(name, null, null), Ct));
        return owner.GetProperty("id").GetGuid();
    }

    /// <summary>Deja la variante llevada por lotes, por el <c>PUT</c> de su perfil logístico (versión 0: todavía sin guardar).</summary>
    public static async Task SetLotTrackingAsync(HttpClient wms, Guid tenantId, Guid variantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{Root(tenantId)}/variant-profiles/{variantId}")
        {
            Content = JsonContent.Create(new
            {
                baseUom = "UND",
                baseUomPrecision = 0,
                tracking = "Lot",
                tracksExpiry = false,
                weightKg = 1.5m,
                volumeM3 = (decimal?)null,
                lengthCm = (decimal?)null,
                widthCm = (decimal?)null,
                heightCm = (decimal?)null,
                storageClass = (string?)null,
                displayUom = (string?)null,
                conversions = Array.Empty<object>(),
                version = 0L,
            }),
        };
        request.Headers.Add("X-Qep-Client", "web");
        await ReadAsync(await wms.SendAsync(request, Ct));
    }

    /// <summary>Un ajuste contabilizado. Sin <paramref name="ownerId"/> es mercancía del dueño propio; <paramref name="lotCode"/>
    /// sólo lo pide una variante llevada por lotes.</summary>
    public static async Task PostStockAsync(
        HttpClient wms, Guid tenantId, Guid warehouseId, Guid binId, Guid variantId, decimal quantity, Guid? ownerId = null,
        string? lotCode = null)
    {
        using var propose = new HttpRequestMessage(HttpMethod.Post, $"{Root(tenantId)}/adjustments")
        {
            Content = JsonContent.Create(new
            {
                warehouseId,
                ownerId,
                reason = "CountVariance",
                note = (string?)null,
                occurredAt = (DateTimeOffset?)null,
                lines = new[]
                {
                    new
                    {
                        locationId = binId,
                        variantId,
                        lotCode,
                        expirationDate = (DateOnly?)null,
                        status = "Available",
                        quantityDelta = quantity,
                        serials = (string[]?)null,
                    },
                },
                autoApprove = true,
            }),
        };
        propose.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var adjustment = await ReadAsync(await wms.SendAsync(propose, Ct));
        await ReadAsync(await wms.PostAsJsonAsync(
            $"{Root(tenantId)}/adjustments/{adjustment.GetProperty("id").GetGuid()}/post",
            new { version = adjustment.GetProperty("version").GetInt64() },
            Ct));
    }

    /// <summary>Lo que haría el worker del inventario, que el host de prueba no corre: aplica cada pedido creado en esta prueba.</summary>
    public static async Task ApplyOrderCreatedEventsAsync(QepApiFactory factory)
    {
        foreach (var message in await OutboxMessagesAsync(factory, OrderCreated))
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
            var applier = scope.ServiceProvider.GetRequiredService<IInventoryEventApplier>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            await applier.ApplyAsync(
                new InventoryMessage(message.Id, OrderCreated, message.PayloadJson, message.OccurredAt, 1), Ct);
            await unitOfWork.SaveChangesAsync(Ct);
        }
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
