using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 613, por HTTP y con los adaptadores reales de Catalog, WMS, Wholesale y Suppliers: una orden confirmada por el mayorista
/// dice qué líneas están por vincular, no se recibe mientras haya alguna (422, y sigue confirmada) y, al vincular la última, se
/// recibe. Los datos son los de seed del harness.
/// </summary>
public sealed class PurchaseOrderLinkApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    /// <summary>
    /// Una orden confirmada con dos líneas: la de ACE-1, que el comprador vinculó antes de confirmar (el producto nace al confirmar), y
    /// una de JAB-2 que agregó el mayorista y queda por vincular.
    /// </summary>
    private static async Task<PurchaseOrderDetailDto> ConfirmedWithAnUnlinkedLineAsync(LinkedPurchasesHarness.LinkedWorld world)
    {
        var buyerTenant = world.BuyerTenant.TenantId;
        await world.LinkNewProductAsync(world.VariantA, "Aceite de cocina", "ACE-1");
        var sent = await TransitionAsync(world.Buyer, buyerTenant, await world.CreateDraftAsync((world.VariantA, 2m)), "send");
        var wholesaleOrderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(wholesaleOrderId, (world.VariantA, 2m, null), (world.VariantB, 1m, null));
        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        return await GetOrderAsync(world.Buyer, buyerTenant, sent.Id);
    }

    [Fact]
    public async Task TheDetailTellsWhichLinesAreUnlinked()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);

        using var request = new HttpRequestMessage(HttpMethod.Get, OrderUrl(world.BuyerTenant.TenantId, confirmed.Id));
        var response = await world.Buyer.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PurchaseOrderLink_detalle_por_vincular_200.json", request, null, response);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var detail = (await response.Content.ReadFromJsonAsync<PurchaseOrderDetailDto>(Ct))!;
        Assert.Equal(("Confirmed", 1, "UnlinkedLines"), (detail.Status, detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.DoesNotContain("receive", detail.AllowedActions);
        var linked = detail.Lines.Single(line => line.Code == "ACE-1");
        var added = detail.Lines.Single(line => line.Code == "JAB-2");
        Assert.Equal(("ACE-1", "Aceite de cocina"), (linked.OwnProduct!.Code, linked.OwnProduct.Name));
        Assert.Equal(linked.VariantId, linked.OwnProduct.VariantId);
        Assert.Null(added.OwnProduct);
        // El null viaja explícito: la pantalla distingue «por vincular» de «campo que no existe».
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var addedJson = document.RootElement.GetProperty("lines").EnumerateArray().Single(line => line.GetProperty("code").GetString() == "JAB-2");
        Assert.Equal(JsonValueKind.Null, addedJson.GetProperty("ownProduct").ValueKind);
    }

    // CA-2: recibir con líneas por vincular responde 422, la orden sigue confirmada, en la misma versión y sin evento de recepción.
    [Fact]
    public async Task ReceivingWithUnlinkedLinesIs422AndTheOrderStaysConfirmed()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);

        using var request = WithIfMatch(
            new HttpRequestMessage(HttpMethod.Post, $"{OrderUrl(buyerTenant, confirmed.Id)}/receive"), confirmed.Version);
        var response = await world.Buyer.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PurchaseOrderLink_recibir_sin_vincular_422.json", request, null, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(PurchasesErrorCodes.LinesUnlinked, await CodeOfAsync(response));
        var read = await GetOrderAsync(world.Buyer, buyerTenant, confirmed.Id);
        Assert.Equal(("Confirmed", confirmed.Version), (read.Status, read.Version));
        Assert.Equal(
            0,
            await ScalarAsync<int>(
                Factory,
                $"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages
                WHERE event_name = 'purchases.order.received.v1' AND correlation_id = {confirmed.Id.ToString("D")}
                """));
    }

    private static string LinkUrl(Guid tenantId, Guid orderId, Guid lineId) => $"{OrderUrl(tenantId, orderId)}/lines/{lineId}/link";

    private static Guid UnlinkedLineOf(PurchaseOrderDetailDto order) => order.Lines.Single(line => line.Code == "JAB-2").Id;

    private static async Task<HttpResponseMessage> PostLinkAsync(
        HttpClient client, Guid tenantId, PurchaseOrderDetailDto order, object body, long? version, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, LinkUrl(tenantId, order.Id, UnlinkedLineOf(order)))
        {
            Content = JsonContent.Create(body),
        };
        if (version is { } value)
        {
            WithIfMatch(request, value);
        }

        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static async Task<PurchaseOrderDetailDto> ReadDetailAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<PurchaseOrderDetailDto>(Ct))!;
    }

    // CA-2 y CA-4: al vincular la última línea por vincular la orden ya se puede recibir, y lo que se recibe lleva la variante vinculada.
    [Fact]
    public async Task LinkingTheLastLineLetsTheOrderBeReceived()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Jabón de tocador", null);

        var linked = await ReadDetailAsync(await PostLinkAsync(
            world.Buyer, buyerTenant, confirmed, new { variantId = own }, confirmed.Version, "PurchaseOrderLink_vincular_producto_propio_200.json"));

        Assert.Equal((0, (string?)null, confirmed.Version + 1), (linked.UnlinkedLineCount, linked.ReceiveBlockedReason, linked.Version));
        Assert.Contains("receive", linked.AllowedActions);
        var line = linked.Lines.Single(candidate => candidate.Code == "JAB-2");
        Assert.Equal((own, false), (line.VariantId!.Value, line.CreatedInCatalog));
        Assert.Equal(("SEG-009", "Jabón de tocador"), (line.OwnProduct!.Code, line.OwnProduct.Name));

        using var receive = WithIfMatch(
            new HttpRequestMessage(HttpMethod.Post, $"{OrderUrl(buyerTenant, linked.Id)}/receive"), linked.Version);
        var received = await world.Buyer.SendAsync(receive, Ct);
        await ApiEvidence.WriteAsync("PurchaseOrderLink_recibir_vinculada_200.json", receive, null, received);
        Assert.Equal("Received", (await ReadDetailAsync(received)).Status);
        var payload = await ScalarAsync<string>(
            Factory,
            $"""
            SELECT payload::text AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'purchases.order.received.v1' AND correlation_id = {linked.Id.ToString("D")}
            """);
        var variants = JsonSerializer.Deserialize<PurchaseOrderReceivedEvent>(payload)!.lines.Select(item => item.variantId).ToList();
        Assert.Contains((Guid?)own, variants);
        Assert.DoesNotContain(null, variants);
    }

    // CA-4: un producto nuevo se crea en el momento (no cuando confirme nadie), con el código elegido, sin precio y con el costo confirmado.
    [Fact]
    public async Task ANewProductIsCreatedAtOnceAndLinked()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        Assert.Equal(0, await VariantsWithCodeAsync(buyerTenant, "JAB-NUEVO"));

        var linked = await ReadDetailAsync(await PostLinkAsync(
            world.Buyer,
            buyerTenant,
            confirmed,
            new { newProduct = new { name = "Jabón nuevo", code = "JAB-NUEVO" } },
            confirmed.Version,
            "PurchaseOrderLink_vincular_producto_nuevo_200.json"));

        var line = linked.Lines.Single(candidate => candidate.Code == "JAB-2");
        Assert.True(line.CreatedInCatalog);
        Assert.Equal(("JAB-NUEVO", "Jabón nuevo"), (line.OwnProduct!.Code, line.OwnProduct.Name));
        Assert.Equal(1, await VariantsWithCodeAsync(buyerTenant, "JAB-NUEVO"));
        var variantId = line.VariantId!.Value;
        Assert.Equal(
            0, await ScalarAsync<int>(Factory, $"""SELECT count(*)::int AS "Value" FROM catalog.product_prices WHERE variant_id = {variantId}"""));
        Assert.Equal(
            PurchaseOrderMath.NetOfVat(LinkedPurchasesHarness.ListPrice, 19m),
            await ScalarAsync<decimal>(
                Factory,
                $"""SELECT amount AS "Value" FROM catalog.product_variant_costs WHERE variant_id = {variantId} AND currency = 'COP'"""));
        Assert.Equal(0, linked.UnlinkedLineCount);
    }

    // CA-4: el vínculo queda para las próximas compras: otra orden con ese producto del mayorista se confirma ya vinculada.
    [Fact]
    public async Task TheLinkIsUsedByTheNextOrder()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        var linked = await ReadDetailAsync(await PostLinkAsync(
            world.Buyer, buyerTenant, confirmed, new { newProduct = new { name = "Jabón nuevo", code = "JAB-NUEVO" } }, confirmed.Version));
        var created = linked.Lines.Single(candidate => candidate.Code == "JAB-2").VariantId!.Value;

        var next = await TransitionAsync(world.Buyer, buyerTenant, await world.CreateDraftAsync((world.VariantB, 3m)), "send");
        await world.ApproveAsync(next.Id);
        await world.ProcessEventsAsync();

        var nextConfirmed = await GetOrderAsync(world.Buyer, buyerTenant, next.Id);
        var line = Assert.Single(nextConfirmed.Lines);
        Assert.Equal((created, false, 0), (line.VariantId!.Value, line.CreatedInCatalog, nextConfirmed.UnlinkedLineCount));
        Assert.Contains("receive", nextConfirmed.AllowedActions);
        Assert.Equal(1, await VariantsWithCodeAsync(buyerTenant, "JAB-NUEVO"));
    }

    // El 409 trae el producto que otra persona ya vinculó, aun con una versión vieja; repetir con ese producto y la versión nueva lo aplica.
    [Fact]
    public async Task AnAlreadyLinkedProductIs409AndCanBeApplied()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        var linkedByAnother = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Jabón de tocador", null);
        var mine = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-010", "Jabón líquido", null);
        await world.LinkOwnProductAsync(world.VariantB, linkedByAnother);

        var conflict = await PostLinkAsync(
            world.Buyer, buyerTenant, confirmed, new { variantId = mine }, confirmed.Version - 1, "PurchaseOrderLink_ya_vinculado_409.json");

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var problem = JsonDocument.Parse(await BodyAsync(conflict));
        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, problem.RootElement.GetProperty("code").GetString());
        var own = problem.RootElement.GetProperty("ownProduct");
        Assert.Equal(
            (linkedByAnother, "SEG-009", false), (own.GetProperty("variantId").GetGuid(), own.GetProperty("code").GetString(), own.GetProperty("pending").GetBoolean()));
        Assert.Equal(1, (await GetOrderAsync(world.Buyer, buyerTenant, confirmed.Id)).UnlinkedLineCount);

        var current = await GetOrderAsync(world.Buyer, buyerTenant, confirmed.Id);
        var applied = await ReadDetailAsync(await PostLinkAsync(
            world.Buyer, buyerTenant, current, new { variantId = linkedByAnother }, current.Version));

        Assert.Equal((0, (Guid?)linkedByAnother), (applied.UnlinkedLineCount, applied.Lines.Single(line => line.Code == "JAB-2").VariantId));
    }

    [Fact]
    public async Task ACodeInUseIs409OnNewProductCode()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        await CreateVariantAsync(world.Buyer, buyerTenant, "JAB-NUEVO", "Otro jabón", null);

        var response = await PostLinkAsync(
            world.Buyer,
            buyerTenant,
            confirmed,
            new { newProduct = new { name = "Jabón nuevo", code = "JAB-NUEVO" } },
            confirmed.Version,
            "PurchaseOrderLink_codigo_en_uso_409.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, problem.RootElement.GetProperty("code").GetString());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("newProduct.code", out _));
        var read = await GetOrderAsync(world.Buyer, buyerTenant, confirmed.Id);
        Assert.Equal((1, confirmed.Version), (read.UnlinkedLineCount, read.Version));
        Assert.Equal(1, await VariantsWithCodeAsync(buyerTenant, "JAB-NUEVO"));
    }

    // Tarjeta 628: la lectura de fotos visibles (la que filtra el copiador) corre fuera de una sesión, como en el procesador de eventos,
    // y con la relación bloqueada no trae la variante; el vínculo con un producto nuevo se guarda igual. Que el copiador no copie lo
    // cubren las pruebas unitarias: aquí no se mira Storage.
    [Fact]
    public async Task ABlockedRelationshipHidesThePhotoFromTheReadAndTheNewProductIsLinked()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        Assert.Contains(world.VariantB, await VisibleImagesAsync(world));

        await world.BlockRelationshipAsync();

        Assert.DoesNotContain(world.VariantB, await VisibleImagesAsync(world));
        var linked = await ReadDetailAsync(await PostLinkAsync(
            world.Buyer, buyerTenant, confirmed, new { newProduct = new { name = "Jabón nuevo", code = "JAB-NUEVO" } }, confirmed.Version));
        Assert.Equal((0, "JAB-NUEVO"), (linked.UnlinkedLineCount, linked.Lines.Single(line => line.Code == "JAB-2").OwnProduct!.Code));
    }

    private async Task<IReadOnlyCollection<Guid>> VisibleImagesAsync(LinkedPurchasesHarness.LinkedWorld world)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var wholesale = scope.ServiceProvider.GetRequiredService<IWholesaleCatalog>();
        var visible = await wholesale.FindVisibleImagesAsync(
            world.BuyerTenant.TenantId, world.WholesalerTenant.TenantId, [world.VariantA, world.VariantB], Ct);
        return visible.Keys.ToList();
    }

    // Dos personas a la vez con un producto nuevo cada una: gana una (200) y la otra recibe el 409 con el producto del ganador. Queda un
    // solo vínculo y un solo producto creado: la perdedora deshace el suyo con su transacción.
    [Fact]
    public async Task TwoPeopleLinkingAtTheSameTimeLeaveOneLink()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);

        var responses = await Task.WhenAll(
            Task.Run(() => PostLinkAsync(
                world.Buyer, buyerTenant, confirmed, new { newProduct = new { name = "Jabón A", code = "JAB-A" } }, confirmed.Version), Ct),
            Task.Run(() => PostLinkAsync(
                world.Buyer, buyerTenant, confirmed, new { newProduct = new { name = "Jabón B", code = "JAB-B" } }, confirmed.Version), Ct));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).Order());
        var winner = await ReadDetailAsync(responses.Single(response => response.StatusCode == HttpStatusCode.OK));
        var winnerLine = winner.Lines.Single(line => line.Code == "JAB-2");
        using var problem = JsonDocument.Parse(await BodyAsync(responses.Single(response => response.StatusCode == HttpStatusCode.Conflict)));
        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, problem.RootElement.GetProperty("code").GetString());
        Assert.Equal(
            winnerLine.VariantId, problem.RootElement.GetProperty("ownProduct").GetProperty("variantId").GetGuid());
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                Factory,
                $"""SELECT count(*)::int AS "Value" FROM purchases.supplier_products WHERE tenant_id = {buyerTenant} AND supplier_variant_id = {world.VariantB}"""));
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                Factory,
                $"""SELECT count(*)::int AS "Value" FROM catalog.product_variants WHERE tenant_id = {buyerTenant} AND code IN ('JAB-A', 'JAB-B')"""));
    }

    // Tarjeta 690, CA-3: vincular una línea toma la variante elegida antes que la fila del vínculo (variante → fila), como quien quita o
    // prefiere un vínculo. Otra transacción tiene la variante y, mientras la petición espera, pide la fila huérfana del origen: si la
    // petición ya tuviera la fila, las dos se abrazarían (40P01).
    [Fact]
    public async Task LinkingALineDoesNotHoldTheLinkWhileItWaitsForTheVariant()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        var mine = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-010", "Jabón líquido", null);
        var orphan = await InsertOrphanLinkAsync(Factory, buyerTenant, world.SupplierId, world.VariantB);
        await using var holder = await OpenLockHolderAsync(Factory);
        await holder.HoldVariantLockAsync(buyerTenant, mine);

        var request = PostLinkAsync(world.Buyer, buyerTenant, confirmed, new { variantId = mine }, confirmed.Version);
        await WaitUntilVariantLockWaitsAsync(Factory, request, buyerTenant, mine);
        await holder.HoldRowAsync(orphan);
        await holder.CommitAsync();

        var response = await request;
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Equal(
            mine,
            await ScalarAsync<Guid>(Factory, $"""SELECT variant_id AS "Value" FROM purchases.supplier_products WHERE id = {orphan}"""));
    }

    [Fact]
    public async Task TheVersionIsRequiredAndChecked()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Jabón de tocador", null);

        var missing = await PostLinkAsync(world.Buyer, buyerTenant, confirmed, new { variantId = own }, version: null);
        var stale = await PostLinkAsync(
            world.Buyer, buyerTenant, confirmed, new { variantId = own }, confirmed.Version - 1, "PurchaseOrderLink_version_vieja_412.json");

        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(stale));
        Assert.Equal(1, (await GetOrderAsync(world.Buyer, buyerTenant, confirmed.Id)).UnlinkedLineCount);
    }

    // Otro tenant (con el permiso en el suyo) o quien sólo lee: 403, nunca 404, y no cambia nada.
    [Fact]
    public async Task AnotherTenantOrAReaderIs403()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Jabón de tocador", null);
        using var otherTenant = CreateClient(
            Factory, world.WholesalerTenant.SubjectId, world.WholesalerTenant.TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
        using var reader = CreateReader(Factory, world.BuyerTenant);

        var evidence = await PostLinkAsync(
            otherTenant, buyerTenant, confirmed, new { variantId = own }, confirmed.Version, "PurchaseOrderLink_otro_tenant_403.json");

        Assert.Equal(HttpStatusCode.Forbidden, evidence.StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostLinkAsync(reader, buyerTenant, confirmed, new { variantId = own }, confirmed.Version)).StatusCode);
        var read = await GetOrderAsync(world.Buyer, buyerTenant, confirmed.Id);
        Assert.Equal((1, confirmed.Version), (read.UnlinkedLineCount, read.Version));
    }

    private Task<int> VariantsWithCodeAsync(Guid tenantId, string code) =>
        ScalarAsync<int>(
            Factory,
            $"""SELECT count(*)::int AS "Value" FROM catalog.product_variants WHERE tenant_id = {tenantId} AND code = {code}""");
}
