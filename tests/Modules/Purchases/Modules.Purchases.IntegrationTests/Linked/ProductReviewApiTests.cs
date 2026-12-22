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
/// Tarjeta 619, por HTTP y con los adaptadores reales de Catalog, WMS, Wholesale y Suppliers: revisar y separar los productos que
/// las compras anteriores emparejaron sólo por código. Los datos son los de seed del harness; la línea emparejada por código se
/// siembra con <see cref="LinkedPurchasesHarness.LinkedWorld.MatchLineByCodeAsync"/> porque ese camino ya no existe.
/// </summary>
public sealed class ProductReviewApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static string ReviewsUrl(Guid tenantId, string query = "") =>
        $"/api/v1/tenants/{tenantId}/purchases/product-reviews{query}";

    /// <summary>
    /// Dos mayoristas del mismo distribuidor y un producto por revisar: «Guante nitrilo M» lo creó Mayorista Central y la línea de
    /// Mayorista Andina se emparejó con él por código. Resolverlo deja la lista en 0 (tarjeta 686).
    /// </summary>
    private sealed record SharedSeed(
        LinkedPurchasesHarness.LinkedWorld Central,
        LinkedPurchasesHarness.LinkedWorld Andina,
        Guid SharedVariantId,
        PurchaseOrderDetailDto CentralOrder,
        PurchaseOrderDetailDto AndinaOrder) : IDisposable
    {
        public Guid TenantId => Central.BuyerTenant.TenantId;

        public void Dispose()
        {
            Central.Dispose();
            Andina.Dispose();
        }
    }

    /// <summary>
    /// Lo de <see cref="SharedSeed"/> y un segundo producto por revisar: «Guante vinilo» ya existía y una línea de Central se emparejó
    /// con él.
    /// </summary>
    private sealed record Seeded(SharedSeed Shared, Guid ExistingVariantId, PurchaseOrderDetailDto ExistingOrder) : IDisposable
    {
        public void Dispose() => Shared.Dispose();
    }

    private async Task<SharedSeed> SeedSharedAsync()
    {
        var central = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var andina = await LinkedPurchasesHarness.AddWholesalerAsync(Factory, central);
        await central.LinkNewProductAsync(central.VariantA, "Guante nitrilo M", "001");
        var centralOrder = await central.ConfirmedOrderAsync((central.VariantA, 2m));
        var shared = centralOrder.Lines.Single().VariantId!.Value;
        // Como los datos de antes de la 611: el producto que creó una compra quedó sin vínculo cuando había dos mayoristas.
        await central.ForgetLinkAsync(central.VariantA);

        var andinaOrder = await andina.ConfirmedOrderAsync((andina.VariantA, 1m));
        await andina.MatchLineByCodeAsync(andinaOrder.Id, andina.VariantA, shared);
        return new SharedSeed(central, andina, shared, centralOrder, andinaOrder);
    }

    private async Task<Seeded> SeedAsync()
    {
        var shared = await SeedSharedAsync();
        var central = shared.Central;
        var existing = await CreateVariantAsync(central.Buyer, shared.TenantId, "002", "Guante vinilo", null);
        var existingOrder = await central.ConfirmedOrderAsync((central.VariantB, 3m));
        await central.MatchLineByCodeAsync(existingOrder.Id, central.VariantB, existing);
        return new Seeded(shared, existing, existingOrder);
    }

    private static async Task<(HttpResponseMessage Response, ProductReviewsResponse? Body)> ListAsync(
        HttpClient client, Guid tenantId, string query = "", string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReviewsUrl(tenantId, query));
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, null, response);
        }

        return (response, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ProductReviewsResponse>(Ct) : null);
    }

    private static string ResolveUrl(Guid tenantId, Guid variantId, string action) =>
        $"{ReviewsUrl(tenantId)}/{variantId}/{action}";

    private static async Task<HttpResponseMessage> ConfirmAsync(
        HttpClient client, Guid tenantId, Guid variantId, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ResolveUrl(tenantId, variantId, "confirm"));
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, null, response);
        }

        return response;
    }

    // Los proveedores vinculados con esa variante, como los lee la pantalla «Proveedores» de la ficha (GET /products/{id}/suppliers).
    private async Task<IReadOnlyList<Guid>> LinkedSuppliersAsync(HttpClient client, Guid tenantId, Guid variantId)
    {
        var suppliers = await client.GetFromJsonAsync<ProductSuppliersDto>(
            $"/api/v1/tenants/{tenantId}/purchases/products/{await ProductIdOfAsync(variantId)}/suppliers", Ct);
        return [.. suppliers!.Items.Where(item => item.VariantId == variantId).Select(item => item.Supplier.Id).Order()];
    }

    private async Task<int> LinkCountAsync(HttpClient client, Guid tenantId, Guid variantId) =>
        (await LinkedSuppliersAsync(client, tenantId, variantId)).Count;

    private Task<Guid> ProductIdOfAsync(Guid variantId) =>
        ScalarAsync<Guid>(
            Factory, $"""SELECT product_id AS "Value" FROM catalog.product_variants WHERE id = {variantId}""");

    private static string SplitUrl(Guid tenantId, Guid variantId) => ResolveUrl(tenantId, variantId, "split");

    private static async Task<HttpResponseMessage> SplitAsync(
        HttpClient client, Guid tenantId, Guid variantId, object body, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, SplitUrl(tenantId, variantId)) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static object NewProductMove(Guid supplierId, Guid supplierVariantId, string name, string code) =>
        new { supplierId, supplierVariantId, newProduct = new { name, code } };

    private static object OwnProductMove(Guid supplierId, Guid supplierVariantId, Guid variantId) =>
        new { supplierId, supplierVariantId, variantId };

    private Task<Guid?> VariantByCodeAsync(Guid tenantId, string code) =>
        ScalarAsync<Guid?>(
            Factory,
            $"""
            SELECT (SELECT id FROM catalog.product_variants WHERE tenant_id = {tenantId} AND code = {code}) AS "Value"
            """);

    // Una huella de las filas de una tabla (cuántas y su contenido), para comparar antes y después sin listar columnas.
    private async Task<string> FingerprintAsync(string table, string where) =>
        await ScalarAsync<string>(
            Factory,
            System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"""
                SELECT count(*)::text || ':' || coalesce(md5(string_agg(row_data::text, '|' ORDER BY row_data::text)), '') AS "Value"
                FROM {table} row_data WHERE {where}
                """));

    // Existente propio por el camino real del WMS: bodega, ubicación y un ajuste contabilizado que arma el ledger y los saldos.
    private async Task PostStockAsync(LinkedPurchasesHarness.LinkedWorld world, Guid variantId, decimal quantity)
    {
        var tenantId = world.BuyerTenant.TenantId;
        using var wms = CreateClient(
            Factory, world.BuyerTenant.SubjectId, tenantId, WmsPermissions.WarehouseManage, WmsPermissions.OwnerManage,
            WmsPermissions.DocumentRead, WmsPermissions.AdjustmentPropose, WmsPermissions.AdjustmentApprove);
        var root = $"/api/v1/tenants/{tenantId}/wms";
        var warehouse = await ReadJsonAsync(await wms.PostAsJsonAsync($"{root}/warehouses", new { code = "BOG", name = "Bodega Bogotá" }, Ct));
        var warehouseId = warehouse.GetProperty("id").GetGuid();
        var zone = await ReadJsonAsync(await wms.PostAsJsonAsync(
            $"{root}/warehouses/{warehouseId}/locations",
            new LocationRequest(null, "A", "Zone", "Storage", false, false, null, null, null, 0, null),
            Ct));
        var bin = await ReadJsonAsync(await wms.PostAsJsonAsync(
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
        var adjustment = await ReadJsonAsync(await wms.SendAsync(propose, Ct));
        await ReadJsonAsync(await wms.PostAsJsonAsync(
            $"{root}/adjustments/{adjustment.GetProperty("id").GetGuid()}/post",
            new { version = adjustment.GetProperty("version").GetInt64() },
            Ct));
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var body = await BodyAsync(response);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    // El documento de entrada abierto de la orden en el WMS: ahí quedó copiada la variante de cada línea (D-8). Usa la bodega y el
    // dueño que dejó PostStockAsync.
    private Task InsertOpenInboundDocumentAsync(Guid tenantId, Guid orderId) =>
        ExecuteAsync(
            Factory,
            $"""
            INSERT INTO wms.inbound_documents
                (id, tenant_id, owner_id, warehouse_id, source_type, source_id, source_number, supplier_name, status, opened_by, opened_at, version)
            SELECT {Guid.CreateVersion7()}, w.tenant_id, o.id, w.id, 'PurchaseOrder', {orderId}, 'OC-0003', 'Mayorista Andina', 'Open',
                   {Guid.CreateVersion7()}, now(), 1
            FROM wms.warehouses w JOIN wms.owners o ON o.tenant_id = w.tenant_id
            WHERE w.tenant_id = {tenantId}
            LIMIT 1
            """);

    // CA-1: el producto que dos mayoristas compraron (el que lo creó va de primero) y el que ya existía y se emparejó con uno solo.
    [Fact]
    public async Task TheListShowsTheProductsMatchedByCode()
    {
        using var seeded = await SeedAsync();

        var (response, body) = await ListAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, evidence: "ProductReviews_lista_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Equal((2, 1, 50), (body!.Total, body.Page, body.PageSize));
        var shared = body.Items[0];
        // Sin wms.stock.read el existente viaja null, aunque el producto maneje inventario.
        Assert.Equal((seeded.Shared.SharedVariantId, "001", "Guante nitrilo M", (decimal?)null), (shared.VariantId, shared.Code, shared.Name, shared.Stock));
        Assert.Equal(
            [
                new ProductReviewSourceDto(
                    seeded.Shared.Central.SupplierId, "Mayorista Central", seeded.Shared.Central.VariantA, "ACE-1", "Aceite", 0m, "ACE-1"),
                new ProductReviewSourceDto(
                    seeded.Shared.Andina.SupplierId, "Mayorista Andina", seeded.Shared.Andina.VariantA, "ACE-1", "Aceite", 0m, "ACE-1-2"),
            ],
            shared.Sources);
        var existing = body.Items[1];
        Assert.Equal((seeded.ExistingVariantId, "002", "Guante vinilo"), (existing.VariantId, existing.Code, existing.Name));
        Assert.Equal(
            [new ProductReviewSourceDto(seeded.Shared.Central.SupplierId, "Mayorista Central", seeded.Shared.Central.VariantB, "JAB-2", "Jabón", 0m, "JAB-2")],
            existing.Sources);
    }

    [Fact]
    public async Task WithoutPendingProductsTheListIsEmpty()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);

        var (response, body) = await ListAsync(
            world.Buyer, world.BuyerTenant.TenantId, evidence: "ProductReviews_vacia_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Empty(body!.Items);
        Assert.Equal(0, body.Total);
    }

    [Fact]
    public async Task ThePageSizeIsCappedAndTheTotalIsWhole()
    {
        using var seeded = await SeedAsync();

        var (_, first) = await ListAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, "?pageSize=1");
        var (_, second) = await ListAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, "?page=2&pageSize=1");

        Assert.Equal((1, 2, 1), (first!.Items.Count, first.Total, first.PageSize));
        Assert.Equal(seeded.Shared.SharedVariantId, first.Items[0].VariantId);
        Assert.Equal(seeded.ExistingVariantId, Assert.Single(second!.Items).VariantId);
    }

    // CA-7: otro tenant (con el permiso en el suyo) o quien no lee órdenes: 403, nunca 404.
    [Fact]
    public async Task AnotherTenantCannotReadTheReviews()
    {
        using var seeded = await SeedAsync();
        using var otherTenant = CreateClient(
            Factory,
            seeded.Shared.Central.WholesalerTenant.SubjectId,
            seeded.Shared.Central.WholesalerTenant.TenantId,
            PurchasesPermissions.OrderManage,
            PurchasesPermissions.OrderRead);
        using var withoutPermission = CreateClient(
            Factory, seeded.Shared.Central.BuyerTenant.SubjectId, seeded.Shared.TenantId, PurchasesPermissions.OrderManage);

        var (foreign, _) = await ListAsync(otherTenant, seeded.Shared.TenantId, evidence: "ProductReviews_otro_tenant_403.json");
        var (denied, _) = await ListAsync(withoutPermission, seeded.Shared.TenantId);

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    // ----- confirm: «son el mismo producto» -----

    // CA-2: todos los orígenes quedan vinculados con el producto, uno solo preferido, y el producto sale de la lista.
    [Fact]
    public async Task ConfirmingLinksEverySourceAndLeavesTheList()
    {
        using var seeded = await SeedAsync();

        var response = await ConfirmAsync(
            seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, "ProductReviews_confirmar_204.json");

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        var suppliers = await seeded.Shared.Central.Buyer.GetFromJsonAsync<ProductSuppliersDto>(
            $"/api/v1/tenants/{seeded.Shared.TenantId}/purchases/products/{await ProductIdOfAsync(seeded.Shared.SharedVariantId)}/suppliers", Ct);
        Assert.Equal(
            [seeded.Shared.Central.SupplierId, seeded.Shared.Andina.SupplierId],
            suppliers!.Items.Select(item => item.Supplier.Id).Order());
        Assert.Equal(1, suppliers.Items.Count(item => item.IsPreferred));
        var (_, list) = await ListAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId);
        Assert.Equal(seeded.ExistingVariantId, Assert.Single(list!.Items).VariantId);
        Assert.Equal(1, list.Total);
    }

    [Fact]
    public async Task ConfirmingTwiceIs409()
    {
        using var seeded = await SeedAsync();
        await ConfirmAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId);

        var second = await ConfirmAsync(
            seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, "ProductReviews_ya_revisado_409.json");

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, await CodeOfAsync(second));
        Assert.Equal(2, await LinkCountAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId));
    }

    // CA-6: dos personas a la vez, una confirma y la otra separa: una lo resuelve y la otra recibe 409, con los vínculos y productos de
    // una sola decisión.
    [Fact]
    public async Task TwoPeopleAtTheSameTimeResolveItOnce()
    {
        using var seeded = await SeedAsync();
        using var other = CreateManager(Factory, seeded.Shared.Central.BuyerTenant);
        var split = new
        {
            moves = new[] { NewProductMove(seeded.Shared.Andina.SupplierId, seeded.Shared.Andina.VariantA, "Guante nitrilo L", "001-2") },
        };

        var responses = await Task.WhenAll(
            ConfirmAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId),
            SplitAsync(other, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, split));

        Assert.Equal(
            [HttpStatusCode.NoContent, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).Order());
        var splitWon = responses[1].StatusCode == HttpStatusCode.NoContent;
        // Una sola decisión: o los dos orígenes quedaron con el producto (y no hay producto nuevo) o uno se fue a un producto nuevo.
        Assert.Equal(splitWon ? 1 : 2, await LinkCountAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId));
        Assert.Equal(splitWon, await VariantByCodeAsync(seeded.Shared.TenantId, "001-2") is not null);
    }

    // Tarjeta 690, CA-3: resolver toma el candado de la variante antes que la fila del vínculo. Otra transacción tiene la variante y,
    // mientras la resolución espera, pide la fila huérfana de un origen (como quien quita o prefiere ese vínculo): si la resolución ya
    // tuviera la fila, las dos se abrazarían y Postgres abortaría una con 40P01.
    [Fact]
    public async Task ResolvingAReviewDoesNotHoldTheLinkWhileItWaitsForTheVariant()
    {
        using var seeded = await SeedAsync();
        var orphan = await InsertOrphanLinkAsync(Factory, seeded.Shared.TenantId, seeded.Shared.Central.SupplierId, seeded.Shared.Central.VariantA);
        await using var holder = await OpenLockHolderAsync(Factory);
        await holder.HoldVariantLockAsync(seeded.Shared.TenantId, seeded.Shared.SharedVariantId);

        var confirm = ConfirmAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId);
        await WaitUntilVariantLockWaitsAsync(Factory, confirm, seeded.Shared.TenantId, seeded.Shared.SharedVariantId);
        await holder.HoldRowAsync(orphan);
        await holder.CommitAsync();

        var response = await confirm;
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        Assert.Equal(
            seeded.Shared.SharedVariantId,
            await ScalarAsync<Guid>(Factory, $"""SELECT variant_id AS "Value" FROM purchases.supplier_products WHERE id = {orphan}"""));
    }

    // CA-7: otro tenant o quien sólo lee órdenes: 403, nunca 404, y no se vincula nada.
    [Fact]
    public async Task AnotherTenantOrAReaderCannotResolve()
    {
        using var seeded = await SeedAsync();
        using var otherTenant = CreateClient(
            Factory,
            seeded.Shared.Central.WholesalerTenant.SubjectId,
            seeded.Shared.Central.WholesalerTenant.TenantId,
            PurchasesPermissions.OrderManage,
            PurchasesPermissions.OrderRead);
        using var reader = CreateClient(Factory, seeded.Shared.Central.BuyerTenant.SubjectId, seeded.Shared.TenantId, PurchasesPermissions.OrderRead);

        var foreign = await ConfirmAsync(otherTenant, seeded.Shared.TenantId, seeded.Shared.SharedVariantId);
        var asReader = await ConfirmAsync(reader, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, "ProductReviews_confirmar_sin_permiso_403.json");

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        Assert.Equal(0, await LinkCountAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId));
    }

    // ----- split: «son distintos» -----

    // CA-3: el origen se va a un producto nuevo (sin precio de venta, con el costo de su compra) y el otro se queda; el producto sale
    // de la lista.
    [Fact]
    public async Task SplittingCreatesTheNewProductAndLeavesTheList()
    {
        using var seeded = await SeedAsync();
        var body = new { moves = new[] { NewProductMove(seeded.Shared.Andina.SupplierId, seeded.Shared.Andina.VariantA, "Guante nitrilo L", "001-2") } };

        var response = await SplitAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, body, "ProductReviews_separar_204.json");

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        var created = (await VariantByCodeAsync(seeded.Shared.TenantId, "001-2"))!.Value;
        Assert.Equal(
            (0, 1),
            (await ScalarAsync<int>(Factory, $"""SELECT count(*)::int AS "Value" FROM catalog.product_prices WHERE variant_id = {created}"""),
             await ScalarAsync<int>(Factory, $"""SELECT count(*)::int AS "Value" FROM catalog.product_variant_costs WHERE variant_id = {created}""")));
        // Cada mayorista está en su producto.
        Assert.Equal([seeded.Shared.Central.SupplierId], await LinkedSuppliersAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId));
        Assert.Equal([seeded.Shared.Andina.SupplierId], await LinkedSuppliersAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, created));
        var (_, list) = await ListAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId);
        Assert.Equal(seeded.ExistingVariantId, Assert.Single(list!.Items).VariantId);
    }

    // Todo o nada: el segundo movimiento trae un código en uso; ni el producto del primero, ni los vínculos, y el producto sigue en la lista.
    [Fact]
    public async Task ATakenCodeRollsEverythingBack()
    {
        using var seeded = await SeedAsync();
        var body = new
        {
            moves = new[]
            {
                NewProductMove(seeded.Shared.Central.SupplierId, seeded.Shared.Central.VariantA, "Guante nuevo", "NUEVO-1"),
                NewProductMove(seeded.Shared.Andina.SupplierId, seeded.Shared.Andina.VariantA, "Guante repetido", "002"),
            },
        };

        var response = await SplitAsync(
            seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, body, "ProductReviews_separar_codigo_en_uso_409.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, await CodeOfAsync(response));
        Assert.Equal(["moves[1].newProduct.code"], await ErrorKeysAsync(response));
        Assert.Null(await VariantByCodeAsync(seeded.Shared.TenantId, "NUEVO-1"));
        Assert.Equal(0, await LinkCountAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId));
        var (_, list) = await ListAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId);
        Assert.Equal(2, list!.Total);
    }

    // CA-4: separar no mueve stock: el ledger y los saldos quedan idénticos y el existente del producto no cambia.
    [Fact]
    public async Task SplittingDoesNotMoveStock()
    {
        using var seeded = await SeedAsync();
        await PostStockAsync(seeded.Shared.Central, seeded.Shared.SharedVariantId, 20m);
        var tenant = seeded.Shared.TenantId;
        var movementsBefore = await FingerprintAsync("wms.stock_movements", $"tenant_id = '{tenant}'");
        var balancesBefore = await FingerprintAsync("wms.stock_balances", $"tenant_id = '{tenant}'");
        Assert.False(movementsBefore.StartsWith("0:", StringComparison.Ordinal), "The stock must exist before the split.");
        var body = new { moves = new[] { NewProductMove(seeded.Shared.Andina.SupplierId, seeded.Shared.Andina.VariantA, "Guante nitrilo L", "001-2") } };

        var response = await SplitAsync(seeded.Shared.Central.Buyer, tenant, seeded.Shared.SharedVariantId, body);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        Assert.Equal(movementsBefore, await FingerprintAsync("wms.stock_movements", $"tenant_id = '{tenant}'"));
        Assert.Equal(balancesBefore, await FingerprintAsync("wms.stock_balances", $"tenant_id = '{tenant}'"));
        var created = (await VariantByCodeAsync(tenant, "001-2"))!.Value;
        Assert.Equal(
            (20m, 0m),
            (await OnHandAsync(tenant, seeded.Shared.SharedVariantId), await OnHandAsync(tenant, created)));
    }

    // CA-5: una orden confirmada sin recepción queda con el producto nuevo y su versión sube; una recibida y una con documento de entrada
    // abierto en el WMS se quedan como estaban.
    [Fact]
    public async Task OnlyOrdersNotYetReceivedAreCorrected()
    {
        using var seeded = await SeedAsync();
        var tenant = seeded.Shared.TenantId;
        await PostStockAsync(seeded.Shared.Central, seeded.Shared.SharedVariantId, 5m);
        var received = await seeded.Shared.Andina.ConfirmedOrderAsync((seeded.Shared.Andina.VariantA, 1m));
        await seeded.Shared.Andina.MatchLineByCodeAsync(received.Id, seeded.Shared.Andina.VariantA, seeded.Shared.SharedVariantId);
        received = await TransitionAsync(seeded.Shared.Andina.Buyer, tenant, await GetOrderAsync(seeded.Shared.Andina.Buyer, tenant, received.Id), "receive");
        var withDocument = await seeded.Shared.Andina.ConfirmedOrderAsync((seeded.Shared.Andina.VariantA, 1m));
        await seeded.Shared.Andina.MatchLineByCodeAsync(withDocument.Id, seeded.Shared.Andina.VariantA, seeded.Shared.SharedVariantId);
        await InsertOpenInboundDocumentAsync(tenant, withDocument.Id);
        var confirmed = await GetOrderAsync(seeded.Shared.Andina.Buyer, tenant, seeded.Shared.AndinaOrder.Id);
        var body = new { moves = new[] { NewProductMove(seeded.Shared.Andina.SupplierId, seeded.Shared.Andina.VariantA, "Guante nitrilo L", "001-2") } };

        var response = await SplitAsync(seeded.Shared.Central.Buyer, tenant, seeded.Shared.SharedVariantId, body);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        var created = (await VariantByCodeAsync(tenant, "001-2"))!.Value;
        var after = await GetOrderAsync(seeded.Shared.Andina.Buyer, tenant, confirmed.Id);
        Assert.Equal((created, confirmed.Version + 1), (Assert.Single(after.Lines).VariantId!.Value, after.Version));
        var receivedAfter = await GetOrderAsync(seeded.Shared.Andina.Buyer, tenant, received.Id);
        Assert.Equal((seeded.Shared.SharedVariantId, received.Version), (Assert.Single(receivedAfter.Lines).VariantId!.Value, receivedAfter.Version));
        var documentAfter = await GetOrderAsync(seeded.Shared.Andina.Buyer, tenant, withDocument.Id);
        Assert.Equal(
            (seeded.Shared.SharedVariantId, withDocument.Version), (Assert.Single(documentAfter.Lines).VariantId!.Value, documentAfter.Version));
    }

    // CA-1 de la tarjeta 686: más de 200 movimientos es un 422 del campo `moves` y nada más; no se evalúa ninguna otra regla del cuerpo.
    // Los 201 son nuevos productos de proveedores inventados: el 422 sale antes de buscar el producto o los orígenes.
    [Fact]
    public async Task TooManyMovesAre422OnTheList()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var moves = Enumerable.Range(0, SplitProductReviewCommand.MaxMoves + 1)
            .Select(index => NewProductMove(Guid.CreateVersion7(), Guid.CreateVersion7(), $"Producto {index}", $"P-{index}"))
            .ToArray();

        var response = await SplitAsync(
            world.Buyer, world.BuyerTenant.TenantId, world.VariantA, new { moves }, "ProductReviews_separar_tope_422.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        Assert.Equal(["moves"], await ErrorKeysAsync(response));
    }

    // CA-5 de la tarjeta 686: con un solo producto pendiente, resolverlo deja la lista en 0 (no «queda el otro»).
    [Fact]
    public async Task ConfirmingTheOnlyPendingProductLeavesTheListEmpty()
    {
        using var shared = await SeedSharedAsync();
        var (_, before) = await ListAsync(shared.Central.Buyer, shared.TenantId);
        Assert.Equal(1, before!.Total);

        var response = await ConfirmAsync(shared.Central.Buyer, shared.TenantId, shared.SharedVariantId);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        var (_, after) = await ListAsync(shared.Central.Buyer, shared.TenantId);
        Assert.Equal(0, after!.Total);
        Assert.Empty(after.Items);
    }

    [Fact]
    public async Task SplittingTheOnlyPendingProductLeavesTheListEmpty()
    {
        using var shared = await SeedSharedAsync();
        var (_, before) = await ListAsync(shared.Central.Buyer, shared.TenantId);
        Assert.Equal(1, before!.Total);
        var body = new { moves = new[] { NewProductMove(shared.Andina.SupplierId, shared.Andina.VariantA, "Guante nitrilo L", "001-2") } };

        var response = await SplitAsync(shared.Central.Buyer, shared.TenantId, shared.SharedVariantId, body);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        var (_, after) = await ListAsync(shared.Central.Buyer, shared.TenantId);
        Assert.Equal(0, after!.Total);
        Assert.Empty(after.Items);
    }

    [Fact]
    public async Task AnInvalidMoveIs422OnItsField()
    {
        using var seeded = await SeedAsync();
        var both = new
        {
            supplierId = seeded.Shared.Andina.SupplierId,
            supplierVariantId = seeded.Shared.Andina.VariantA,
            variantId = seeded.ExistingVariantId,
            newProduct = new { name = "Guante nitrilo L", code = "001-2" },
        };

        var response = await SplitAsync(
            seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, new { moves = new[] { both } }, "ProductReviews_separar_invalido_422.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(["moves[0].variantId"], await ErrorKeysAsync(response));
        Assert.Equal(0, await LinkCountAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId));
    }

    // CA-7: otro tenant o quien sólo lee órdenes: 403, nunca 404, y no cambia nada.
    [Fact]
    public async Task AnotherTenantOrAReaderCannotSplit()
    {
        using var seeded = await SeedAsync();
        using var otherTenant = CreateClient(
            Factory,
            seeded.Shared.Central.WholesalerTenant.SubjectId,
            seeded.Shared.Central.WholesalerTenant.TenantId,
            PurchasesPermissions.OrderManage,
            PurchasesPermissions.OrderRead);
        using var reader = CreateClient(Factory, seeded.Shared.Central.BuyerTenant.SubjectId, seeded.Shared.TenantId, PurchasesPermissions.OrderRead);
        var body = new { moves = new[] { NewProductMove(seeded.Shared.Andina.SupplierId, seeded.Shared.Andina.VariantA, "Guante nitrilo L", "001-2") } };

        var foreign = await SplitAsync(
            otherTenant, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, body, "ProductReviews_separar_otro_tenant_403.json");
        var asReader = await SplitAsync(reader, seeded.Shared.TenantId, seeded.Shared.SharedVariantId, body);

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        Assert.Equal(0, await LinkCountAsync(seeded.Shared.Central.Buyer, seeded.Shared.TenantId, seeded.Shared.SharedVariantId));
        Assert.Null(await VariantByCodeAsync(seeded.Shared.TenantId, "001-2"));
    }

    private Task<decimal> OnHandAsync(Guid tenantId, Guid variantId) =>
        ScalarAsync<decimal>(
            Factory,
            $"""
            SELECT coalesce(sum(s.on_hand), 0) AS "Value"
            FROM wms.v_stock_summary s JOIN wms.owners o ON o.id = s.owner_id AND o.tenant_id = s.tenant_id
            WHERE s.tenant_id = {tenantId} AND o.kind = 'Self' AND s.variant_id = {variantId}
            """);
}
