using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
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

    [Fact]
    public async Task LinkingToAnOwnProductShowsItInTheCatalog()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var own = await CreateVariantAsync(world.Buyer, world.BuyerTenant.TenantId, "SEG-008", "Guante nitrilo M (par)", null);
        var body = new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId = own };

        var response = await LinkedPurchasesHarness.PostLinkAsync(world.Buyer, world.BuyerTenant.TenantId, body, "SupplierProduct_vincular_producto_propio_201.json");

        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        Assert.Null(response.Headers.Location);
        var created = (await response.Content.ReadFromJsonAsync<SupplierProductDto>(Ct))!;
        Assert.Equal((world.SupplierId, world.VariantA), (created.SupplierId, created.SupplierVariantId));
        Assert.Equal(new OwnProductDto(own, "SEG-008", "Guante nitrilo M (par)", false), created.OwnProduct);

        using var request = new HttpRequestMessage(HttpMethod.Get, world.CatalogUrl());
        var catalogResponse = await world.Buyer.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("SupplierProduct_catalogo_con_producto_propio_200.json", request, null, catalogResponse);
        var page = (await catalogResponse.Content.ReadFromJsonAsync<SupplierCatalogPageDto>(Ct))!;
        Assert.Equal(created.OwnProduct, page.Items.Single(item => item.VariantId == world.VariantA).OwnProduct);
        Assert.All(page.Items.Where(item => item.VariantId != world.VariantA), item => Assert.Null(item.OwnProduct));
        // El null viaja explícito: la pantalla distingue «sin vincular» de «campo que no existe».
        using var document = JsonDocument.Parse(await catalogResponse.Content.ReadAsStringAsync(Ct));
        Assert.All(
            document.RootElement.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("variantId").GetGuid() != world.VariantA),
            item => Assert.Equal(JsonValueKind.Null, item.GetProperty("ownProduct").ValueKind));
    }

    // CA-2: un producto nuevo no se crea en el alta, queda pendiente hasta que el mayorista confirme.
    [Fact]
    public async Task ANewProductIsPendingUntilTheWholesalerConfirms()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var body = new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, newProduct = new { name = "Aceite nuevo", code = "ACE-1-2" } };

        var response = await LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, body, "SupplierProduct_vincular_producto_nuevo_201.json");

        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var created = (await response.Content.ReadFromJsonAsync<SupplierProductDto>(Ct))!;
        Assert.Equal(new OwnProductDto(null, "ACE-1-2", "Aceite nuevo", true), created.OwnProduct);
        Assert.Equal(
            0,
            await ScalarAsync<int>(
                Factory,
                $"""SELECT count(*)::int AS "Value" FROM catalog.product_variants WHERE tenant_id = {buyerTenant} AND code = 'ACE-1-2'"""));
        // El catálogo lo dibuja pendiente, con el código y el nombre elegidos.
        var page = (await world.Buyer.GetFromJsonAsync<SupplierCatalogPageDto>(world.CatalogUrl(), Ct))!;
        Assert.Equal(created.OwnProduct, page.Items.Single(item => item.VariantId == world.VariantA).OwnProduct);
    }

    [Fact]
    public async Task LinkingTwiceIs409WithTheLinkedProduct()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var first = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var second = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Guante nitrilo L (par)", null);
        await LinkedPurchasesHarness.EnsureCreatedAsync(await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer, buyerTenant, new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId = first }));

        var response = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer,
            buyerTenant,
            new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId = second },
            "SupplierProduct_ya_vinculado_409.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, problem.RootElement.GetProperty("code").GetString());
        var own = problem.RootElement.GetProperty("ownProduct");
        Assert.Equal((first, "SEG-008", false), (own.GetProperty("variantId").GetGuid(), own.GetProperty("code").GetString(), own.GetProperty("pending").GetBoolean()));
    }

    [Fact]
    public async Task ACodeInUseIs409OnNewProductCode()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        await CreateVariantAsync(world.Buyer, buyerTenant, "ACE-1", "Aceite de cocina propio", null);

        var response = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer,
            buyerTenant,
            new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, newProduct = new { name = "Aceite nuevo", code = "ACE-1" } },
            "SupplierProduct_codigo_en_uso_409.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, problem.RootElement.GetProperty("code").GetString());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("newProduct.code", out _));
        Assert.Equal(0, await LinkCountAsync(buyerTenant, world.SupplierId));
    }

    // CA-3: dos altas a la vez del mismo producto del proveedor dejan una fila; la otra responde 409 con el ganador.
    [Fact]
    public async Task TwoLinksAtTheSameTimeLeaveOneAndTheOtherIs409()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var first = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var second = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Guante nitrilo L (par)", null);

        var responses = await Task.WhenAll(
            Task.Run(() => LinkedPurchasesHarness.PostLinkAsync(
                world.Buyer, buyerTenant, new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId = first }), Ct),
            Task.Run(() => LinkedPurchasesHarness.PostLinkAsync(
                world.Buyer, buyerTenant, new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId = second }), Ct));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).Order());
        Assert.Equal(1, await LinkCountAsync(buyerTenant, world.SupplierId));
        var winner = await ScalarAsync<Guid>(
            Factory,
            $"""SELECT variant_id AS "Value" FROM purchases.supplier_products WHERE tenant_id = {buyerTenant} AND supplier_id = {world.SupplierId}""");
        using var problem = JsonDocument.Parse(await BodyAsync(responses.Single(response => response.StatusCode == HttpStatusCode.Conflict)));
        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, problem.RootElement.GetProperty("code").GetString());
        Assert.Equal(winner, problem.RootElement.GetProperty("ownProduct").GetProperty("variantId").GetGuid());
    }

    // CA-3 con un producto nuevo: dos altas idénticas (mismo producto del mayorista, mismo código) chocan en los dos índices únicos o
    // en la consulta de códigos; la perdedora responde el 409 del vínculo con el producto pendiente del ganador, no el del código.
    [Fact]
    public async Task TwoIdenticalNewProductLinksAtTheSameTimeLeaveOneAndTheOtherIs409Linked()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var body = new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, newProduct = new { name = "Aceite nuevo", code = "ACE-1-2" } };

        var responses = await Task.WhenAll(
            Task.Run(() => LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, body), Ct),
            Task.Run(() => LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, body), Ct));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).Order());
        Assert.Equal(1, await LinkCountAsync(buyerTenant, world.SupplierId));
        using var problem = JsonDocument.Parse(await BodyAsync(responses.Single(response => response.StatusCode == HttpStatusCode.Conflict)));
        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, problem.RootElement.GetProperty("code").GetString());
        var own = problem.RootElement.GetProperty("ownProduct");
        Assert.Equal(("ACE-1-2", true), (own.GetProperty("code").GetString(), own.GetProperty("pending").GetBoolean()));
    }

    // Tarjeta 690, CA-3: el alta de un mayorista toma la variante elegida antes que la fila del vínculo (variante → fila), como quien quita o
    // prefiere un vínculo. Otra transacción tiene la variante y, mientras el alta espera, pide la fila huérfana del producto del mayorista:
    // si el alta ya tuviera la fila, las dos se abrazarían (40P01).
    [Fact]
    public async Task LinkingAWholesalerProductDoesNotHoldTheLinkWhileItWaitsForTheVariant()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var orphan = await InsertOrphanLinkAsync(Factory, buyerTenant, world.SupplierId, world.VariantA);
        await using var holder = await OpenLockHolderAsync(Factory);
        await holder.HoldVariantLockAsync(buyerTenant, own);

        var request = LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer, buyerTenant, new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId = own });
        await WaitUntilVariantLockWaitsAsync(Factory, request, buyerTenant, own);
        await holder.HoldRowAsync(orphan);
        await holder.CommitAsync();

        var response = await request;
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        Assert.Equal(
            own,
            await ScalarAsync<Guid>(Factory, $"""SELECT variant_id AS "Value" FROM purchases.supplier_products WHERE id = {orphan}"""));
    }

    // CA-7: otro tenant (con el permiso en el suyo) o quien sólo lee: 403 en las tres rutas, nunca 404.
    [Fact]
    public async Task AnotherTenantOrAReaderIs403()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        using var otherTenant = CreateClient(
            Factory, world.WholesalerTenant.SubjectId, world.WholesalerTenant.TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
        using var reader = CreateReader(Factory, world.BuyerTenant);
        var body = new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId = own };

        var evidence = await LinkedPurchasesHarness.PostLinkAsync(otherTenant, buyerTenant, body, "SupplierProduct_otro_tenant_403.json");

        Assert.Equal(HttpStatusCode.Forbidden, evidence.StatusCode);
        foreach (var client in new[] { otherTenant, reader })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await LinkedPurchasesHarness.PostLinkAsync(client, buyerTenant, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(CandidatesUrl(world, world.VariantA), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(world.CatalogUrl(), Ct)).StatusCode);
        }

        Assert.Equal(0, await LinkCountAsync(buyerTenant, world.SupplierId));
    }

    private Task<int> LinkCountAsync(Guid tenantId, Guid supplierId) =>
        ScalarAsync<int>(
            Factory,
            $"""SELECT count(*)::int AS "Value" FROM purchases.supplier_products WHERE tenant_id = {tenantId} AND supplier_id = {supplierId}""");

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
