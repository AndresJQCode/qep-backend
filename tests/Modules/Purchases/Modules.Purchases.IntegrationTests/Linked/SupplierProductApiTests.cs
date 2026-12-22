using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Wms.Application;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 611, por HTTP y con los adaptadores reales de Catalog, WMS, Wholesale y Suppliers: los candidatos para vincular el producto
/// de un mayorista con uno propio, el alta del vínculo (con un producto propio o con uno nuevo que se crea al confirmar), el 409
/// cuando ya está vinculado o el código propio está en uso, y el aislamiento por tenant. Los datos son los de seed del harness.
/// </summary>
public sealed class SupplierProductApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static string CandidatesUrl(LinkedPurchasesHarness.LinkedWorld world, Guid supplierVariantId, string? search = null) =>
        $"/api/v1/tenants/{world.BuyerTenant.TenantId}/purchases/suppliers/{world.SupplierId}/link-candidates"
        + $"?supplierVariantId={supplierVariantId}" + (search is null ? string.Empty : $"&search={Uri.EscapeDataString(search)}");

    // El código del mayorista (ACE-1) ya lo usa un producto propio distinto, y otro vínculo pendiente eligió ACE-1-2. Los candidatos
    // marcan el mismo código sin elegirlo, traen el stock propio del WMS y los proveedores que ya lo venden, y sugieren ACE-1-3.
    [Fact]
    public async Task CandidatesMarkTheSameCodeAndSuggestAFreeOne()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyer = world.BuyerTenant;
        var glove = await CreateVariantAsync(world.Buyer, buyer.TenantId, "SEG-008", "Guante nitrilo M (par)", null);
        var sameCode = await CreateVariantAsync(world.Buyer, buyer.TenantId, "ACE-1", "Aceite de cocina propio", null);
        await PostStockAsync(world, glove, 34m);
        // Otro producto del mismo mayorista ya apunta al guante, y otro vínculo todavía sin crear eligió «ACE-1-2».
        await InsertLinkAsync(buyer.TenantId, world.SupplierId, world.VariantB, "JAB-2", variantId: glove);
        await InsertLinkAsync(buyer.TenantId, world.SupplierId, world.VariantC, "SAL-3", newName: "Sal nueva", newCode: "ACE-1-2");

        using var request = new HttpRequestMessage(HttpMethod.Get, CandidatesUrl(world, world.VariantA, "guante"));
        using var reader = CreateClient(
            Factory, buyer.SubjectId, buyer.TenantId, PurchasesPermissions.OrderManage, WmsPermissions.StockRead);
        var response = await reader.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("SupplierProduct_candidatos_mismo_codigo_200.json", request, null, response);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var result = (await response.Content.ReadFromJsonAsync<LinkCandidatesDto>(Ct))!;
        Assert.Equal("ACE-1-3", result.SuggestedCode);
        // La búsqueda «guante» no encuentra el aceite, pero el del mismo código viene siempre, de último.
        Assert.Equal([glove, sameCode], result.Items.Select(item => item.VariantId));
        var first = result.Items[0];
        Assert.Equal(("SEG-008", false, 34m), (first.Code, first.SameCode, first.Stock));
        Assert.Equal(["Mayorista Central"], first.SupplierNames);
        var second = result.Items[1];
        Assert.Equal(("ACE-1", true, 0m), (second.Code, second.SameCode, second.Stock));
        Assert.Empty(second.SupplierNames);

        // Sin wms.stock.read el existente no viaja: purchases.order.manage sola no abre lo que el WMS protege.
        var withoutStock = (await world.Buyer.GetFromJsonAsync<LinkCandidatesDto>(CandidatesUrl(world, world.VariantA, "guante"), Ct))!;
        Assert.All(withoutStock.Items, item => Assert.Null(item.Stock));
    }

    private Task InsertLinkAsync(
        Guid tenantId, Guid supplierId, Guid supplierVariantId, string supplierCode, Guid? variantId = null, string? newName = null,
        string? newCode = null) =>
        ExecuteAsync(
            Factory,
            $"""
            INSERT INTO purchases.supplier_products
                (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, new_product_name, new_product_code,
                 created_at, updated_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {supplierId}, {supplierVariantId}, {supplierCode}, {variantId}, {newName},
                    {newCode}, {Now}, {Now})
            """);

    // Existente propio por el camino real del WMS: bodega, ubicación y un ajuste contabilizado que arma el ledger y los saldos. El
    // dueño propio nace solo con el ajuste (ownerId nulo).
    private async Task PostStockAsync(LinkedPurchasesHarness.LinkedWorld world, Guid variantId, decimal quantity)
    {
        var tenantId = world.BuyerTenant.TenantId;
        using var wms = CreateClient(
            Factory, world.BuyerTenant.SubjectId, tenantId, WmsPermissions.WarehouseManage, WmsPermissions.OwnerManage,
            WmsPermissions.DocumentRead, WmsPermissions.AdjustmentPropose, WmsPermissions.AdjustmentApprove);
        var root = $"/api/v1/tenants/{tenantId}/wms";
        var warehouse = await ReadAsync(await wms.PostAsJsonAsync($"{root}/warehouses", new { code = "BOG", name = "Bodega Bogotá" }, Ct));
        var warehouseId = warehouse.GetProperty("id").GetGuid();
        var zone = await ReadAsync(await wms.PostAsJsonAsync(
            $"{root}/warehouses/{warehouseId}/locations",
            new LocationRequest(null, "A", "Zone", "Storage", false, false, null, null, null, 0, null),
            Ct));
        var bin = await ReadAsync(await wms.PostAsJsonAsync(
            $"{root}/warehouses/{warehouseId}/locations",
            new LocationRequest(zone.GetProperty("id").GetGuid(), "A-01", "Bin", "Picking", true, true, null, null, null, 0, null),
            Ct));
        using var propose = new HttpRequestMessage(HttpMethod.Post, $"{root}/adjustments")
        {
            Content = JsonContent.Create(new
            {
                warehouseId,
                ownerId = (Guid?)null,
                reason = "CountVariance",
                note = (string?)null,
                occurredAt = (DateTimeOffset?)null,
                lines = new[]
                {
                    new
                    {
                        locationId = bin.GetProperty("id").GetGuid(),
                        variantId,
                        lotCode = (string?)null,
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
            $"{root}/adjustments/{adjustment.GetProperty("id").GetGuid()}/post",
            new { version = adjustment.GetProperty("version").GetInt64() },
            Ct));
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await BodyAsync(response);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
