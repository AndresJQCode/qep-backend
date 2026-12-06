using System.Net;
using System.Net.Http.Json;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Doble capa de tenant (spec T3a §8): un llamador de otro tenant sobre recursos de este recibe 403, nunca 404, en cada ruta de
/// recepción y en la resolución de una novedad de recepción. La política deja pasar el permiso; lo frena la revalidación del handler.</summary>
public sealed class InboundTenantIsolationApiTests
{
    public static TheoryData<string, string> EveryInboundRoute() =>
        new()
        {
            { "GET", "/inbound/receivable-orders" },
            { "POST", "/inbound-documents" },
            { "GET", "/inbound-documents" },
            { "GET", "/inbound-documents/{id}" },
            { "POST", "/inbound-documents/{id}/receipts" },
            { "POST", "/inbound-documents/{id}/close" },
            { "GET", "/receipts/{id}" },
            { "POST", "/receipts/{id}/counts" },
            { "POST", "/receipts/{id}/confirm" },
            { "POST", "/receipts/{id}/discard" },
            { "POST", "/receipts/{id}/handling-units" },
            { "POST", "/receipts/{id}/handling-units/labels" },
            { "POST", "/incidents/{id}/resolve" },
        };

    [Theory]
    [MemberData(nameof(EveryInboundRoute))]
    public async Task AnotherTenantGets403(string method, string route)
    {
        await using var f = await ReceivingFixture.CreateAsync();
        // Recursos reales de este tenant: el 403 no puede venir de que no existan.
        var variant = await f.VariantAsync("TI-1");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(ReceivingFixture.Line(variant, 5)).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await SeedTenantAsync(f.Factory, OtherTenantId);
        using var stranger = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var id = route.StartsWith("/receipts", StringComparison.Ordinal) ? receipt.Id : document.Id;
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{WmsUrl()}{route.Replace("{id}", id.ToString())}");
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new
            {
                version = 1,
                sourceType = "PurchaseOrder",
                sourceId = document.SourceId,
                warehouseId = f.WarehouseId,
                variantId = variant,
                delta = 1,
                countedAt = DateTimeOffset.UtcNow,
                resolution = "Accept",
                acceptShortfall = false,
                kind = "Pallet",
                handlingUnitIds = new[] { Guid.NewGuid() },
            });
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        var response = await stranger.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }
}
